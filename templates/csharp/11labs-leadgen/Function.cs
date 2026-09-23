using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using SinchFunctions.AI;
using SinchFunctions.AI.ElevenLabs;
using SinchFunctions.Controllers;

namespace SinchFunctions
{
    /// <summary>Places outbound calls and hands them to an ElevenLabs AI agent over Voice API v2.</summary>
    public class FunctionController(
        FunctionContext context,
        IConfiguration configuration,
        ILogger<FunctionController> logger,
        AgentState agentState)
        : SinchController(context, configuration, logger)
    {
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

            var agentNumber = VoiceController.AgentNumber(Configuration, agentState);

            if (string.IsNullOrEmpty(agentNumber))
            {
                Logger.LogError("No ElevenLabs number available. Check ELEVENLABS_AUTO_CONFIGURE or ELEVENLABS_SIP_NUMBER");
                return StatusCode(500, new
                {
                    success = false,
                    error = "No number is imported into ElevenLabs yet. Leave ELEVENLABS_AUTO_CONFIGURE on, or set ELEVENLABS_SIP_NUMBER"
                });
            }

            var phoneNumber = request.PhoneNumber.Trim();
            if (phoneNumber.Length > 0 && char.IsDigit(phoneNumber[0]) && !phoneNumber.StartsWith("+"))
            {
                phoneNumber = "+" + phoneNumber;
            }

            var headers = AgentHeaders(request.Variables);

            Logger.LogInformation("Making outbound call: To={PhoneNumber}", phoneNumber);

            try
            {
                var response = await Context.Voice.CallAsync(Dial.Phone(phoneNumber), new DialOptions
                {
                    From = Dial.Phone(agentNumber),
                    OnAnswer = new CommandBuilder().DialAgent(AgentProvider.ElevenLabs, agentNumber, new DialAgentOptions
                    {
                        LiveLeg = Client.OriginLeg,
                        From = Dial.Phone(phoneNumber),
                        Headers = headers
                    })
                });

                Logger.LogInformation("Outbound call initiated: SessionId={SessionId}", response.SessionId);

                return Ok(new
                {
                    success = true,
                    message = "Outbound call initiated",
                    sessionId = response.SessionId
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
        /// Turns the caller-supplied variables into extra SIP headers for the agent leg. Each one
        /// rides the SIP INVITE as an X- header, so the agent prompt reads it prefixed:
        /// "customer_name" arrives as {{sip_customer_name}}. Dial.Sip rejects a CR, LF or NUL in a
        /// name or value before it reaches the wire.
        /// </summary>
        private static Dictionary<string, string>? AgentHeaders(Dictionary<string, object>? variables)
        {
            if (variables == null || variables.Count == 0)
            {
                return null;
            }

            return variables
                .Where(v => v.Value != null)
                .ToDictionary(v => $"X-{v.Key}", v => v.Value.ToString()!);
        }
    }

    public class OutboundCallRequest
    {
        public string PhoneNumber { get; set; } = string.Empty;

        /// <summary>
        /// Dynamic variables to personalize the conversation. Each one rides the SIP INVITE as an
        /// X- header, so the agent prompt reads it prefixed: "customer_name" below arrives as
        /// {{sip_customer_name}}.
        /// </summary>
        public Dictionary<string, object>? Variables { get; set; }
    }

    /// <summary>Handles the ElevenLabs post-call webhook.</summary>
    public class MyAgentWebhooksController(ILogger<MyAgentWebhooksController> logger) : AgentController
    {
        /// <summary>
        /// Handle post-call webhook from ElevenLabs.
        /// Called after each call completes with transcript, metadata, and analysis.
        ///
        /// SETUP REQUIRED: Configure this webhook in your ElevenLabs dashboard:
        /// 1. Go to https://elevenlabs.io/app/developers/webhooks
        /// 2. Add Post-Call Webhook URL: https://your-function.fn-dev.sinch.com/webhook/elevenlabs/post-call
        /// 3. Enable the webhook and save
        ///
        /// The webhook carries the full transcript, duration, metadata, and AI-generated analysis
        /// (sentiment, intent, custom fields). Fetch it on demand instead with
        /// ElevenLabs.GetConversationDetails(conversationId).
        /// </summary>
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

            // TODO: Trigger follow-up actions based on call outcome
            // Example: Access collected data
            // if (webhook.Data.Analysis?.CallSuccessful == "success") {
            //     var collectedData = webhook.Data.Analysis.DataCollectionResults;
            //
            //     // Access collected email (string)
            //     if (collectedData?.TryGetValue("email", out var emailResult) == true) {
            //         var email = emailResult.Value; // Already a string
            //         logger.LogInformation("Collected email rationale: {Rationale}", emailResult.Rationale);
            //         // await _emailService.SendConfirmation(email);
            //     }
            //
            //     // Access collected phone number (integer/number stored as string)
            //     if (collectedData?.TryGetValue("phone_number", out var phoneResult) == true) {
            //         var phone = phoneResult.Value; // String value
            //         logger.LogInformation("Collected phone number, type: {Type}", phoneResult.JsonSchema?.Type);
            //     }
            //
            //     // Access boolean field (convert from string)
            //     if (collectedData?.TryGetValue("interested", out var interestedResult) == true) {
            //         if (bool.TryParse(interestedResult.Value, out var interested)) {
            //             logger.LogInformation("Customer interested: {Interested}", interested);
            //         }
            //     }
            // }
            //
            // Example: Check evaluation criteria
            // if (webhook.Data.Analysis?.EvaluationCriteriaResults != null) {
            //     foreach (var (key, criteria) in webhook.Data.Analysis.EvaluationCriteriaResults) {
            //         logger.LogInformation("Criteria '{Key}': {Result}", key, criteria.Result);
            //     }
            // }

            return Ok();
        }
    }
}
