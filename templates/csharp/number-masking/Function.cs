using SinchFunctions.Utils;
using SinchFunctions.Models;
using SinchFunctions.Voice.V2;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SinchFunctions
{
    /// <summary>
    /// Number Masking Template - C# Version
    /// Enables anonymous communication between two parties through a Sinch number
    ///
    /// This template demonstrates number masking functionality where two parties
    /// can communicate through a proxy Sinch number without revealing their real numbers.
    ///
    /// Voice API v2: Sinch delivers call.* events to POST / and the handlers below answer
    /// them with command lists. The v1 ice/ace/pie/dice shape is legacy - see README.md.
    ///
    /// Authentication:
    /// REST API endpoints are protected with [Authorize], which validates
    /// incoming requests using your project's API key and secret via HTTP Basic Auth.
    /// The voice webhook is NOT protected by [Authorize] - Sinch signs it with the voice
    /// service secret and the runtime verifies that signature itself.
    ///
    /// To call protected endpoints:
    ///   curl -u YOUR_API_KEY:YOUR_API_SECRET https://your-function-url/v1/mask
    /// </summary>
    public class FunctionController : SinchVoiceController
    {
        /// <summary>Bridge both legs join, so each party hears the other.</summary>
        private const string BridgeName = "bridge";

        /// <summary>Name given to the inbound leg, so the dialled leg can end it.</summary>
        private const string OriginLeg = "origin";

        /// <summary>Name given to the leg dialled out to the far party.</summary>
        private const string DestinationLeg = "destination";

        /// <summary>Hard cap on a masked call, in seconds.</summary>
        private const int MaxCallSeconds = 3600;

        /// <summary>
        /// Initialize controller with context, configuration, and logger
        /// </summary>
        public FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
            : base(context, configuration, logger)
        {
        }

        /// <summary>
        /// Voice v2 handlers. call.incoming routes the masked call, call.hangup logs it, and
        /// every other event answers 204.
        /// </summary>
        protected override CallHandlers Handlers => new()
        {
            Incoming = RouteMaskedCall,
            Completed = LogCallEnded
        };

        /// <summary>
        /// ICE is abstract on the base class. This template is v2-only, so it answers 200 and
        /// nothing else - the routing lives in <see cref="Handlers"/>.
        /// </summary>
        public override Task<IActionResult> Ice([FromBody] IceCallbackModel callbackData) =>
            Task.FromResult<IActionResult>(Ok());

        /// <summary>
        /// call.incoming - a party dialled the Sinch number. Look the session up and bridge the
        /// call to the other party, presenting the Sinch number as caller id.
        /// </summary>
        private async Task<Plan?> RouteMaskedCall(WebhookRequest request)
        {
            var cli = EndpointNumber(request.Call?.From);
            var sinchNumber = EndpointNumber(request.Call?.To);
            var sessionKey = SessionKey(cli, sinchNumber);

            var verbose = Configuration["VERBOSE"] == "true";
            if (verbose)
            {
                Logger.LogInformation("Number masking call received from {Cli} to {SinchNumber}", cli, sinchNumber);
            }

            // Look up session using sinch number as key
            var session = await Context.Cache.Get<MaskingSession>(sessionKey);

            if (session == null)
            {
                if (verbose)
                {
                    Logger.LogWarning("No session found for number {SinchNumber} and cli {Cli}", sinchNumber, cli);
                }
                return PlaySessionExpired();
            }

            // Check if session is expired
            if (DateTime.UtcNow > session.ExpiresAt)
            {
                if (verbose)
                {
                    Logger.LogInformation("Session expired, cleaning up session for {SessionKey}", sessionKey);
                }
                await Context.Cache.Delete(sessionKey);
                return PlaySessionExpired();
            }

            var plan = new CommandBuilder()
                .Answer()
                .BridgeCall(BridgeName)
                .Dial(Dial.Phone(session.ConnectTo), new DialOptions
                {
                    CallName = DestinationLeg,
                    // The dialled number the caller reached is the caller id the far party sees,
                    // so neither party learns the other's number.
                    From = Dial.Phone(sinchNumber),
                    MaxDuration = MaxCallSeconds,
                    OnAnswer = new CommandBuilder().BridgeCall(BridgeName),
                    // The far party hanging up, or never picking up at all, ends the caller's leg.
                    // Without these the caller is left on a bridge with nothing on the other side.
                    EndOnHangup = OriginLeg,
                    EndOnFailure = OriginLeg
                })
                .Build();

            plan.CallName = OriginLeg;
            // The other direction: the caller hanging up first ends the leg dialled out to the far
            // party. Only the call-level onHangup ties the two together, and it exists on webhook
            // responses alone - without it the far party is stranded on a live, billed leg.
            plan.OnHangup = new CommandBuilder().Hangup(DestinationLeg);

            return plan;
        }

        /// <summary>
        /// call.hangup / call.failed - the call ended. Sessions expire on their TTL, so there is
        /// nothing to clean up.
        /// </summary>
        private Task<Plan?> LogCallEnded(WebhookRequest request)
        {
            Logger.LogInformation("Masked call ended: event={Event}, callId={CallId}",
                request.Event, request.Call?.CallId);

            return Task.FromResult<Plan?>(null);
        }


        // ============================================
        // REST API Endpoints for Session Management
        // ============================================

        /// <summary>
        /// POST /v1/mask - Create a new masking session
        /// </summary>
        [Authorize]
        [HttpPost("v1/mask")]
        public async Task<IActionResult> CreateMaskingSession([FromBody] CreateSessionRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.NumberA) || string.IsNullOrWhiteSpace(request.NumberB))
            {
                return BadRequest(new { error = "numberA and numberB are required" });
            }

            if (request.SessionDurationMinutes <= 0)
            {
                return BadRequest(new { error = "sessionDurationMinutes must be greater than zero" });
            }

            // Get configuration
            var sinchNumber = Configuration["SINCH_NUMBER"] ?? "+15558881234";
            var maxDuration = int.TryParse(Configuration["MAX_SESSION_DURATION_MINUTES"], out var parsed) && parsed > 0
                ? parsed
                : 1440;

            // Calculate session duration
            var duration = Math.Min(request.SessionDurationMinutes, maxDuration);
            var expiresAt = DateTime.UtcNow.AddMinutes(duration);
            var ttlSeconds = duration * 60;

            var session = new MaskingSession
            {
                ConnectTo = request.NumberB,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = expiresAt,

                Metadata = request.Metadata ?? new Dictionary<string, object>()
            };

            // Each party gets its own key, so either one dialling the Sinch number resolves to the other
            var keyA = SessionKey(request.NumberA, sinchNumber);
            var keyB = SessionKey(request.NumberB, sinchNumber);

            await Context.Cache.Set(keyA, session, ttlSeconds);

            session.ConnectTo = request.NumberA;
            await Context.Cache.Set(keyB, session, ttlSeconds);

            Logger.LogInformation("Masking session created for {NumberA} <-> {NumberB}, duration: {Duration} minutes",
                request.NumberA, request.NumberB, duration);

            return StatusCode(201, new
            {
                sessionIds = new string[] { keyA, keyB },
                expiresAt = expiresAt.ToString("O"),
                status = "active"
            });
        }

        /// <summary>
        /// GET /v1/mask/{sessionId} - Get session status
        /// </summary>
        [Authorize]
        [HttpGet("v1/mask/{sessionId}")]
        public async Task<IActionResult> GetMaskingSession(string sessionId)
        {
            var session = await Context.Cache.Get<MaskingSession>(sessionId);
            if (session == null )
            {
                return NotFound(new { error = "Session not found" });
            }

            // Check if expired
            if (DateTime.UtcNow > session.ExpiresAt)
            {
                await Context.Cache.Delete(sessionId);
                return NotFound(new { error = "Session expired" });
            }

            return Ok(session);
        }

        /// <summary>
        /// DELETE /v1/mask/{sessionId} - Delete a masking session
        /// </summary>
        [Authorize]
        [HttpDelete("v1/mask/{sessionId}")]
        public async Task<IActionResult> DeleteMaskingSession([FromRoute]string? sessionId)
        {
            if (string.IsNullOrEmpty(sessionId))
            {
                return BadRequest("Session ID is required");
            }

            await Context.Cache.Delete(sessionId);

            Logger.LogInformation("Masking session {SessionId} deleted", sessionId);
            return NoContent();
        }

        // ============================================
        // Helper Methods
        // ============================================

        /// <summary>
        /// Build the cache key for one party of a session. '+' is stripped so that an E.164
        /// number and its bare-digit form resolve to the same session.
        /// </summary>
        private static string SessionKey(string? partyNumber, string? sinchNumber) =>
            $"{partyNumber}{sinchNumber}".Replace("+", "");

        /// <summary>
        /// Pull a dialable number out of a v2 endpoint. `call.from` and `call.to` are endpoint
        /// objects, not bare strings, and only the phone and SIP members carry an address to key
        /// a session on.
        /// </summary>
        private static string EndpointNumber(Voice.V2.Endpoint? endpoint) => endpoint switch
        {
            PhoneEndpoint phone => phone.Phone.Number,
            SipEndpoint sip => sip.Sip.Endpoint,
            _ => string.Empty
        };

        /// <summary>
        /// Answer, explain that there is no session, and hang up.
        /// </summary>
        private static Plan PlaySessionExpired() =>
            new CommandBuilder()
                .Answer()
                .Say("Sorry, this masking session has expired or does not exist. Please contact support for assistance.")
                .Hangup()
                .Build();
    }

    // ============================================
    // Request/Response Models
    // ============================================

    /// <summary>
    /// Request model for creating a new masking session
    /// </summary>
    public class CreateSessionRequest
    {
        public string NumberA { get; set; } = string.Empty;
        public string NumberB { get; set; } = string.Empty;
        public int SessionDurationMinutes { get; set; } = 15; // Default 15 minutes
        public Dictionary<string, object>? Metadata { get; set; }
    }

    /// <summary>
    /// Represents a masking session stored in cache
    /// </summary>
    public class MaskingSession
    {
        public string ConnectTo { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public Dictionary<string, object> Metadata { get; set; } = new();
    }
}
