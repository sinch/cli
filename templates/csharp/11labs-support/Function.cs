using System.Text.RegularExpressions;
using SinchFunctions.AI;
using SinchFunctions.AI.ElevenLabs;
using SinchFunctions.Controllers;

namespace SinchFunctions
{
    /// <summary>Connects inbound calls to an ElevenLabs conversational AI agent over Voice API v2.</summary>
    public class FunctionController(
        FunctionContext context,
        IConfiguration configuration,
        ILogger<FunctionController> logger,
        AgentState agentState)
        : SinchVoiceController(context, configuration, logger)
    {
        /// <summary>Cap on the agent leg, in seconds.</summary>
        private const int AgentMaxDuration = 3600;

        /// <summary>Name of the leg dialled to ESCALATION_PHONE.</summary>
        private const string EscalationLeg = "escalation";

        protected override CallFlow OnIncoming(Call call, CommandBuilder builder)
        {
            Logger.LogInformation("Incoming call {Call}", call.CallId);

            var escalationPhone = EscalationPhone();

            if (escalationPhone is not string phone)
            {
                return ConnectToAgent(builder.Answer(), AgentNumber(call));
            }

            return builder
                .Answer()
                .Menu("main", menu => menu
                    .Prompt("Welcome to our customer support line. Press 1 to speak with our AI assistant, or press 0 to reach a person.")
                    .RepeatPrompt("Press 1 for AI assistant, or 0 to reach a person.")
                    .InputTimeout(5)
                    .RepeatCount(2)
                    .MaxLength(1)
                    .AddOption("0", c => c
                        .Say("Connecting you now.")
                        .DialPhone(phone, new BridgeToOptions { LegName = EscalationLeg }))
                    .AddOption("1", c => ConnectToAgent(c, AgentNumber(call)))
                    .OnFail(c => c.Say("No input received. Goodbye.").Hangup()));
        }

        protected override void OnCompleted(string eventName, Call call) =>
            Logger.LogInformation("Call ended: {Event} {Call}", eventName, call.CallId);

        /// <summary>
        /// The number ElevenLabs routes on, in E.164: SINCH_NUMBER (set on deploy) first, then the
        /// number auto-configuration imported and recorded on startup. ELEVENLABS_SIP_NUMBER is still
        /// read for functions deployed before SINCH_NUMBER.
        /// </summary>
        /// <remarks>
        /// The dialled number is the last resort, not the first: auto-configuration imports exactly
        /// one number into ElevenLabs, so on an application holding several numbers the one the
        /// caller happened to dial is not necessarily the one an agent is attached to.
        /// </remarks>
        private string AgentNumber(Call call)
        {
            var configured = new[] { Configuration["SINCH_NUMBER"], Configuration["ELEVENLABS_SIP_NUMBER"] }
                .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))?.Trim();

            if (!string.IsNullOrEmpty(configured))
            {
                return configured;
            }

            var imported = agentState.PhoneNumber?.Trim();

            if (!string.IsNullOrEmpty(imported))
            {
                return imported;
            }

            return call.To is PhoneEndpoint dialled ? dialled.Phone.Number : string.Empty;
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
        /// Adds the commands that dial the ElevenLabs agent in, onto whatever the caller has
        /// already built — the top-level <c>call.incoming</c> response, or a menu option's own
        /// nested builder, which already knows the live leg it was reached from.
        /// </summary>
        /// <remarks>
        /// ElevenLabs routes an inbound SIP call by the number in the user part, not by agent id:
        /// whichever agent is attached to that number in ElevenLabs answers. <c>DialAgent</c>
        /// bridges to whichever leg is already live and tears both legs down together on its own —
        /// it never renames a leg it didn't create, so calling it from inside the menu option is
        /// exactly as safe as calling it from <c>OnIncoming</c> directly.
        /// </remarks>
        private CommandBuilder ConnectToAgent(CommandBuilder builder, string number)
        {
            if (string.IsNullOrEmpty(number))
            {
                Logger.LogError(
                    "No ElevenLabs number available - leave ELEVENLABS_AUTO_CONFIGURE on, or set SINCH_NUMBER");

                return builder
                    .Say("Sorry, our AI assistant is unavailable right now. Please try again later.")
                    .Hangup();
            }

            return builder.DialAgent(AgentProvider.ElevenLabs, number, new DialAgentOptions
            {
                MaxCallDuration = AgentMaxDuration
            });
        }
    }

    /// <summary>Handles the ElevenLabs conversation-init and post-call webhooks.</summary>
    public class MyAgentWebhooksController(ILogger<MyAgentWebhooksController> logger) : AgentController
    {
        public override async Task<IActionResult> HandleConversationInitWebhook([FromBody] ConversationInitRequest request)
        {
            logger.LogInformation(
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

        public override async Task<IActionResult> HandlePostCallWebhook([FromBody] AgentPostCallWebhook webhook)
        {
            if (webhook?.Data == null)
            {
                logger.LogWarning("Post-call webhook received with null data");
                return BadRequest("Missing webhook data");
            }

            logger.LogInformation(
                "Post-call webhook: ConversationId={ConversationId}, Duration={Duration}s, Status={Status}, CallSuccessful={CallSuccessful}",
                webhook.Data.ConversationId,
                webhook.Data.Metadata?.CallDurationSecs,
                webhook.Data.Status,
                webhook.Data.Analysis?.CallSuccessful);

            logger.LogInformation("Conversation had {TurnCount} turns", webhook.Data.Transcript?.Count ?? 0);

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
            //         logger.LogInformation("Criteria '{Key}': {Result} - {Rationale}",
            //             key, criteria.Result, criteria.Rationale);
            //     }
            // }

            return Ok();
        }
    }
}
