using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using SinchFunctions.AI.ElevenLabs;
using SinchFunctions.Controllers;
using SinchFunctions.Models;
using SinchFunctions.Utils;
using SinchFunctions.Voice.V2;

namespace SinchFunctions
{
    /// <summary>
    /// ElevenLabs Customer Support Template
    ///
    /// Connect inbound calls to ElevenLabs AI agents for customer support,
    /// information lines, appointment scheduling, and intelligent call routing.
    ///
    /// Features:
    /// - DTMF menu in front of the agent
    /// - Bridged SIP leg to the ElevenLabs agent
    /// - Caller personalization via conversation init webhook
    /// - Post-call transcript and analytics
    /// - No API key required for inbound calls
    /// </summary>
    public class FunctionController : SinchVoiceController
    {
        /// <summary>
        /// SIP host ElevenLabs terminates agent calls on. Note the "rtc" — plain
        /// sip.elevenlabs.io is a different host and does not answer.
        /// </summary>
        private const string AgentSipHost = "sip.rtc.elevenlabs.io";

        /// <summary>ElevenLabs serves plain SIP on 5060 and TLS on 5061.</summary>
        private const SipTransport AgentSipTransport = SipTransport.Tcp;

        /// <summary>Cap on the agent leg, in seconds.</summary>
        private const int AgentMaxDuration = 3600;

        /// <summary>Bridge the caller and the agent leg both join.</summary>
        private const string BridgeName = "bridge";

        /// <summary>Name given to the inbound leg, so the agent leg can end it.</summary>
        private const string InboundLeg = "origin";

        /// <summary>Name of the leg dialled to the agent.</summary>
        private const string AgentLeg = "agent";

        /// <summary>Name of the leg dialled to ESCALATION_PHONE.</summary>
        private const string EscalationLeg = "escalation";

        private readonly AgentState _agentState;

        /// <summary>
        /// Initialize controller for handling voice callbacks
        /// </summary>
        public FunctionController(
            FunctionContext context,
            IConfiguration configuration,
            ILogger<FunctionController> logger,
            AgentState agentState)
            : base(context, configuration, logger)
        {
            _agentState = agentState;
        }

        /// <summary>
        /// Voice API v2 delivers every <c>call.*</c> event here. The menu resolves both options
        /// itself, so nothing reaches Manage on the happy path. With no ESCALATION_PHONE
        /// configured there is no human to offer, so the call skips the menu entirely and goes
        /// straight to the AI agent.
        /// </summary>
        protected override CallHandlers Handlers => new()
        {
            Incoming = request =>
            {
                Logger.LogInformation("Incoming call {Call}", request.Call);

                var escalationPhone = EscalationPhone();
                Plan plan;

                if (escalationPhone is string phone)
                {
                    plan = new CommandBuilder()
                        .Answer()
                        .Menu("main", menu => menu
                            .Prompt("Welcome to our customer support line. Press 1 to speak with our AI assistant, or press 0 to reach a person.")
                            .RepeatPrompt("Press 1 for AI assistant, or 0 to reach a person.")
                            .InputTimeout(5)
                            .RepeatCount(2)
                            .MaxLength(1)
                            .Match("0", c => c
                                .Say("Connecting you now.")
                                .BridgeCall(BridgeName)
                                .Dial(phone, new DialOptions
                                {
                                    CallName = EscalationLeg,
                                    OnAnswer = new CommandBuilder().BridgeCall(BridgeName),
                                    EndOnHangup = InboundLeg,
                                    EndOnFailure = InboundLeg
                                }))
                            .Match("1", ConnectToAgent(new CommandBuilder(), AgentNumber(request)))
                            .OnFail(c => c.Say("No input received. Goodbye.").Hangup()))
                        .Build();
                }
                else
                {
                    plan = ConnectToAgent(new CommandBuilder().Answer(), AgentNumber(request)).Build();
                }

                // Naming the inbound leg is what lets the agent or escalation leg end it when
                // that leg hangs up. Honoured on call.incoming only.
                plan.CallName = InboundLeg;

                return Task.FromResult<Plan?>(plan);
            },

            Completed = request =>
            {
                Logger.LogInformation("Call ended: {Event} {Call}", request.Event, request.Call);

                return Task.FromResult<Plan?>(null);
            }
        };

        // Voice v2 never calls this, but the base class still declares it.
        public override Task<IActionResult> Ice([FromBody] IceCallbackModel callbackData) =>
            Task.FromResult<IActionResult>(Ok());

        /// <summary>
        /// The number ElevenLabs routes on, in E.164: ELEVENLABS_SIP_NUMBER first, then the number
        /// auto-configuration imported and recorded on startup.
        /// </summary>
        /// <remarks>
        /// The dialled number is the last resort, not the first: auto-configuration imports exactly
        /// one number into ElevenLabs, so on an application holding several numbers the one the
        /// caller happened to dial is not necessarily the one an agent is attached to.
        /// </remarks>
        private string AgentNumber(WebhookRequest request)
        {
            var configured = Configuration["ELEVENLABS_SIP_NUMBER"]?.Trim();

            if (!string.IsNullOrEmpty(configured))
            {
                return configured;
            }

            var imported = _agentState.PhoneNumber?.Trim();

            if (!string.IsNullOrEmpty(imported))
            {
                return imported;
            }

            return request.Call?.To is PhoneEndpoint dialled ? dialled.Phone.Number : string.Empty;
        }

        /// <summary>
        /// ESCALATION_PHONE, trimmed, or null when it's unset, blank, or not a plausible E.164
        /// number. A malformed value falls back to the AI-only flow rather than dialling a
        /// destination the platform would reject, with one warning logged so a typo doesn't fail
        /// silently.
        /// </summary>
        private string? EscalationPhone()
        {
            var configured = Configuration["ESCALATION_PHONE"]?.Trim();

            if (string.IsNullOrEmpty(configured))
            {
                return null;
            }

            if (!Regex.IsMatch(configured, @"^\+\d{6,15}$"))
            {
                Logger.LogWarning("ESCALATION_PHONE '{Value}' is not a valid E.164 number - ignoring it", configured);
                return null;
            }

            return configured;
        }

        /// <summary>
        /// Adds the commands that put the caller on the bridge and dial the ElevenLabs agent
        /// into it, onto whatever the caller has already built.
        /// </summary>
        /// <remarks>
        /// ElevenLabs routes an inbound SIP call by the number in the user part, not by agent id:
        /// whichever agent is attached to that number in ElevenLabs answers. Both legs end
        /// together: whichever way the agent leg goes away, the caller is not left on a bridge
        /// with nothing on the other side.
        /// </remarks>
        private CommandBuilder ConnectToAgent(CommandBuilder builder, string number)
        {
            if (string.IsNullOrEmpty(number))
            {
                Logger.LogError(
                    "No ElevenLabs number available - leave ELEVENLABS_AUTO_CONFIGURE on, or set ELEVENLABS_SIP_NUMBER");

                return builder
                    .Say("Sorry, our AI assistant is unavailable right now. Please try again later.")
                    .Hangup();
            }

            return builder
                .BridgeCall(BridgeName)
                .Dial(Dial.Sip($"sip:{number}@{AgentSipHost}:5060", AgentSipTransport), new DialOptions
                {
                    CallName = AgentLeg,
                    MaxDuration = AgentMaxDuration,
                    OnAnswer = new CommandBuilder().BridgeCall(BridgeName),
                    EndOnHangup = InboundLeg,
                    EndOnFailure = InboundLeg
                });
        }
    }

    /// <summary>
    /// Controller for handling ElevenLabs webhooks.
    /// Provides caller personalization and post-call analytics.
    /// </summary>
    public class MyAgentWebhooksController : AgentController
    {
        private readonly ILogger<MyAgentWebhooksController> _logger;

        public MyAgentWebhooksController(ILogger<MyAgentWebhooksController> logger)
        {
            _logger = logger;
        }

        /// <summary>
        /// Handle conversation initialization webhook.
        /// This allows you to personalize the agent's behavior based on caller ID.
        ///
        /// Webhook URL: https://your-function.fn-dev.sinch.com/webhook/elevenlabs/conversation-init
        /// </summary>
        public override async Task<IActionResult> HandleConversationInitWebhook([FromBody] ConversationInitRequest request)
        {
            _logger.LogInformation(
                "Conversation init webhook: CallerId={CallerId}, AgentId={AgentId}",
                request.CallerId, request.AgentId);

            // TODO: Look up customer information by caller ID
            // Example:
            // var customer = await _database.Customers.FindByPhoneAsync(request.CallerId);
            //
            // if (customer != null) {
            //     return Ok(new ConversationInitResponse {
            //         Type = "conversation_initiation_client_data",
            //         DynamicVariables = new Dictionary<string, object> {
            //             ["customer_name"] = customer.Name,
            //             ["account_tier"] = customer.Tier,
            //             ["last_order_date"] = customer.LastOrderDate,
            //             ["is_verified"] = customer.IsVerified
            //         }
            //     });
            // }

            // Default response: return caller ID as a variable
            return Ok(new ConversationInitResponse
            {
                Type = "conversation_initiation_client_data",
                DynamicVariables = new Dictionary<string, object>
                {
                    ["caller_id"] = request.CallerId ?? "unknown",
                    ["customer_name"] = "valued customer"
                }
            });
        }

        /// <summary>
        /// Handle post-call webhook from ElevenLabs.
        /// Called after each call completes with transcript, metadata, and analysis.
        ///
        /// SETUP REQUIRED: Configure this webhook in your ElevenLabs dashboard:
        /// 1. Go to https://elevenlabs.io/app/developers/webhooks
        /// 2. Add Post-Call Webhook URL: https://your-function.fn-dev.sinch.com/webhook/elevenlabs/post-call
        /// 3. Enable the webhook and save
        ///
        /// The webhook will receive:
        /// - Full conversation transcript
        /// - Call duration and metadata
        /// - AI-generated analysis and summary
        /// - Custom fields (sentiment, intent, etc.)
        ///
        /// Alternatively, you can fetch conversation details on-demand using:
        /// var conversation = await ElevenLabs.GetConversationDetails(conversationId);
        /// </summary>
        public override async Task<IActionResult> HandlePostCallWebhook([FromBody] AgentPostCallWebhook webhook)
        {
            if (webhook?.Data == null)
            {
                _logger.LogWarning("Post-call webhook received with null data");
                return BadRequest("Missing webhook data");
            }

            _logger.LogInformation(
                "Post-call webhook: ConversationId={ConversationId}, Duration={Duration}s, Status={Status}, CallSuccessful={CallSuccessful}",
                webhook.Data.ConversationId,
                webhook.Data.Metadata?.CallDurationSecs,
                webhook.Data.Status,
                webhook.Data.Analysis?.CallSuccessful);

            // Log transcript turns
            if (webhook.Data.Transcript != null && webhook.Data.Transcript.Count > 0)
            {
                _logger.LogInformation("Conversation had {TurnCount} turns", webhook.Data.Transcript.Count);

                // Example: Log full conversation
                foreach (var turn in webhook.Data.Transcript)
                {
                    _logger.LogDebug("{Role}: {Message}", turn.Role, turn.Message);
                }
            }

            // Log AI summary if available
            if (!string.IsNullOrEmpty(webhook.Data.Analysis?.TranscriptSummary))
            {
                _logger.LogInformation("AI Summary: {Summary}", webhook.Data.Analysis.TranscriptSummary);
            }

            // TODO: Save transcript and metadata to your database
            // Example:
            // await _database.CallLogs.InsertAsync(new CallLog {
            //     ConversationId = webhook.Data.ConversationId,
            //     AgentId = webhook.Data.AgentId,
            //     Duration = webhook.Data.Metadata?.CallDurationSecs ?? 0,
            //     Status = webhook.Data.Status,
            //     CallSuccessful = webhook.Data.Analysis?.CallSuccessful == "success",
            //     TranscriptSummary = webhook.Data.Analysis?.TranscriptSummary,
            //     Cost = webhook.Data.Metadata?.Cost,
            //     Timestamp = DateTimeOffset.FromUnixTimeSeconds(webhook.EventTimestamp).DateTime
            // });

            // TODO: Trigger follow-up actions based on conversation outcome
            // Example: Check evaluation criteria
            // if (webhook.Data.Analysis?.EvaluationCriteriaResults != null) {
            //     foreach (var (key, criteria) in webhook.Data.Analysis.EvaluationCriteriaResults) {
            //         _logger.LogInformation("Criteria '{Key}': {Result} - {Rationale}",
            //             key, criteria.Result, criteria.Rationale);
            //     }
            // }

            return Ok();
        }
    }
}
