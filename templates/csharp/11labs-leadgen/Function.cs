using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using SinchFunctions.AI.ElevenLabs;
using SinchFunctions.Controllers;
using SinchFunctions.Utils;
using SinchFunctions.Voice.V2;

namespace SinchFunctions
{
    /// <summary>
    /// ElevenLabs Lead Generation Template
    ///
    /// Make outbound calls using ElevenLabs AI agents for lead generation,
    /// appointment reminders, surveys, and other outbound campaigns.
    ///
    /// Features:
    /// - HTTP endpoint to trigger outbound calls programmatically
    /// - Voice API v2: Sinch dials the customer and bridges the ElevenLabs agent in on answer
    /// - Dynamic variable injection for personalized conversations
    /// - Post-call webhook handling for transcripts and analytics
    /// - Secure API key management via user-secrets
    /// </summary>
    [Route("")]
    public class FunctionController : SinchController
    {
        private readonly AgentState _agentState;

        /// <summary>
        /// Initialize controller with the ElevenLabs auto-configuration state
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
        /// Checks the HTTP Basic Auth credentials on the request against
        /// CALL_API_USERNAME and CALL_API_PASSWORD. Until both are configured
        /// every caller is rejected.
        /// </summary>
        private bool CallerAuthorized()
        {
            var username = Configuration["CALL_API_USERNAME"];
            var password = Configuration["CALL_API_PASSWORD"];

            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            {
                Logger.LogWarning("Outbound calls rejected: set CALL_API_USERNAME and CALL_API_PASSWORD to open POST /call/make");
                return false;
            }

            if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header)
                || !"Basic".Equals(header.Scheme, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrEmpty(header.Parameter))
            {
                return false;
            }

            byte[] supplied;
            try
            {
                supplied = Convert.FromBase64String(header.Parameter);
            }
            catch (FormatException)
            {
                return false;
            }

            return CryptographicOperations.FixedTimeEquals(supplied, Encoding.UTF8.GetBytes($"{username}:{password}"));
        }

        /// <summary>
        /// Make an outbound call with ElevenLabs AI agent
        /// POST /call/make
        ///
        /// Requires HTTP Basic Auth with CALL_API_USERNAME and CALL_API_PASSWORD.
        ///
        /// Request body:
        /// {
        ///   "phoneNumber": "+15551234567",
        ///   "variables": {
        ///     "customer_name": "John Doe",
        ///     "appointment_date": "March 15th",
        ///     "appointment_time": "2:30 PM"
        ///   }
        /// }
        ///
        /// Sinch dials the customer first and only brings the agent up once somebody answers, so
        /// an unanswered number costs nothing on the ElevenLabs side.
        /// </summary>
        [HttpPost("call/make")]
        public async Task<IActionResult> MakeOutboundCall([FromBody] OutboundCallRequest request)
        {
            if (!CallerAuthorized())
            {
                Response.Headers.WWWAuthenticate = "Basic realm=\"11labs-leadgen\"";
                return Unauthorized(new { success = false, error = "Unauthorized" });
            }

            if (request == null || string.IsNullOrEmpty(request.PhoneNumber))
            {
                return BadRequest(new { success = false, error = "Phone number is required" });
            }

            var agentNumber = VoiceController.AgentNumber(Configuration, _agentState);

            if (string.IsNullOrEmpty(agentNumber))
            {
                Logger.LogError("No ElevenLabs number available. Check ELEVENLABS_AUTO_CONFIGURE or ELEVENLABS_SIP_NUMBER");
                return StatusCode(500, new {
                    success = false,
                    error = "No number is imported into ElevenLabs yet. Leave ELEVENLABS_AUTO_CONFIGURE on, or set ELEVENLABS_SIP_NUMBER"
                });
            }

            // Normalize phone number (handle URL encoding issues)
            var phoneNumber = request.PhoneNumber.Trim();
            if (phoneNumber.Length > 0 && char.IsDigit(phoneNumber[0]) && !phoneNumber.StartsWith("+"))
            {
                phoneNumber = "+" + phoneNumber;
            }

            Logger.LogInformation("Making outbound call: To={PhoneNumber}", phoneNumber);

            try
            {
                var result = await Context.Voice.BridgeAsync(
                    Dial.Phone(phoneNumber),
                    VoiceController.AgentEndpoint(agentNumber, request.Variables),
                    new BridgeOptions { From = Dial.Phone(agentNumber) });

                Logger.LogInformation("Outbound call initiated: SessionId={SessionId}", result.SessionId);

                return Ok(new
                {
                    success = true,
                    message = "Outbound call initiated",
                    sessionId = result.SessionId
                });
            }
            catch (ArgumentException ex)
            {
                Logger.LogWarning("Rejected outbound call: {Reason}", ex.Message);
                return BadRequest(new { success = false, error = ex.Message });
            }
            catch (HttpRequestException ex)
            {
                Logger.LogError(ex, "Voice API rejected the outbound call");
                return StatusCode(502, new
                {
                    success = false,
                    error = "Failed to place the call with the Voice API",
                    details = ex.Message
                });
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Unexpected error making outbound call");
                return StatusCode(500, new
                {
                    success = false,
                    error = "An unexpected error occurred",
                    details = ex.Message
                });
            }
        }

        /// <summary>
        /// Health check endpoint
        /// GET /health
        /// </summary>
        [HttpGet("health")]
        public IActionResult HealthCheck()
        {
            var agentId = Configuration["ELEVENLABS_AGENT_ID"];

            // Calls need a number imported into ElevenLabs: the one auto-configuration imported on
            // startup, or the one named by ELEVENLABS_SIP_NUMBER
            var hasNumber = !string.IsNullOrEmpty(VoiceController.AgentNumber(Configuration, _agentState));

            var isConfigured = !string.IsNullOrEmpty(agentId) && hasNumber;

            return Ok(new
            {
                status = "healthy",
                configured = isConfigured,
                timestamp = DateTime.UtcNow
            });
        }
    }

    /// <summary>
    /// Request model for making outbound calls
    /// </summary>
    public class OutboundCallRequest
    {
        /// <summary>
        /// Phone number to call (E.164 format: +15551234567)
        /// </summary>
        public string PhoneNumber { get; set; } = string.Empty;

        /// <summary>
        /// Dynamic variables to personalize the conversation. Each one rides the SIP INVITE as an
        /// X- header, so the agent prompt reads it prefixed: "customer_name" below arrives as
        /// {{sip_customer_name}}.
        ///
        /// Example:
        /// {
        ///   "customer_name": "John Doe",
        ///   "appointment_date": "March 15th",
        ///   "confirmation_code": "ABC123"
        /// }
        /// </summary>
        public Dictionary<string, object>? Variables { get; set; }
    }

    /// <summary>
    /// Controller for handling ElevenLabs webhooks.
    /// Processes post-call data including transcripts and call metadata.
    /// </summary>
    public class MyAgentWebhooksController : AgentController
    {
        private readonly ILogger<MyAgentWebhooksController> _logger;

        public MyAgentWebhooksController(ILogger<MyAgentWebhooksController> logger)
        {
            _logger = logger;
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

            // TODO: Trigger follow-up actions based on call outcome
            // Example: Access collected data
            // if (webhook.Data.Analysis?.CallSuccessful == "success") {
            //     var collectedData = webhook.Data.Analysis.DataCollectionResults;
            //
            //     // Access collected email (string)
            //     if (collectedData?.TryGetValue("email", out var emailResult) == true) {
            //         var email = emailResult.Value; // Already a string
            //         _logger.LogInformation("Collected email: {Email} (rationale: {Rationale})",
            //             email, emailResult.Rationale);
            //         // await _emailService.SendConfirmation(email);
            //     }
            //
            //     // Access collected phone number (integer/number stored as string)
            //     if (collectedData?.TryGetValue("phone_number", out var phoneResult) == true) {
            //         var phone = phoneResult.Value; // String value
            //         _logger.LogInformation("Phone: {Phone}, Type: {Type}", phone, phoneResult.JsonSchema?.Type);
            //     }
            //
            //     // Access boolean field (convert from string)
            //     if (collectedData?.TryGetValue("interested", out var interestedResult) == true) {
            //         if (bool.TryParse(interestedResult.Value, out var interested)) {
            //             _logger.LogInformation("Customer interested: {Interested}", interested);
            //         }
            //     }
            // }
            //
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
