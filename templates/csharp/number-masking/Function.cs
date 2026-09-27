namespace SinchFunctions
{
    /// <summary>Two parties reach each other through a shared Sinch number without seeing either real one.</summary>
    public class FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
        : SinchVoiceController(context, configuration, logger)
    {
        private const int MaxCallSeconds = 3600;

        private bool Verbose => Configuration["VERBOSE"] == "true";

        protected override async Task<CallFlow> OnIncomingAsync(Call call, CommandBuilder builder)
        {
            var cli = call.FromNumber ?? string.Empty;
            var sinchNumber = call.ToNumber ?? string.Empty;
            var sessionKey = SessionKey(cli, sinchNumber);

            if (Verbose)
            {
                Logger.LogInformation("Number masking call received from {Cli} to {SinchNumber}", cli, sinchNumber);
            }

            var session = await Context.Cache.Get<MaskingSession>(sessionKey);

            if (session == null)
            {
                if (Verbose)
                {
                    Logger.LogWarning("No session found for number {SinchNumber} and cli {Cli}", sinchNumber, cli);
                }
                return SessionExpired(builder);
            }

            if (DateTime.UtcNow > session.ExpiresAt)
            {
                if (Verbose)
                {
                    Logger.LogInformation("Session expired, cleaning up session for {SessionKey}", sessionKey);
                }
                await Context.Cache.Delete(sessionKey);
                return SessionExpired(builder);
            }

            return builder.Answer().DialPhone(session.ConnectTo, new BridgeToOptions { MaxDuration = MaxCallSeconds });
        }

        protected override void OnCompleted(string eventName, Call call)
        {
            Logger.LogInformation("Masked call ended: event={Event}, callId={CallId}", eventName, call.CallId);
        }

        // ============================================
        // REST API Endpoints for Session Management
        // ============================================

        [Authorize]
        [HttpPost("v1/mask")]
        public async Task<IActionResult> CreateMaskingSession([FromBody] CreateSessionRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.NumberA) || string.IsNullOrWhiteSpace(request.NumberB))
            {
                return BadRequest(new { error = "numberA and numberB are required" });
            }

            // The function's own number (set on deploy) unless the caller names another one.
            var sinchNumber = string.IsNullOrWhiteSpace(request.SinchNumber) ? Configuration["SINCH_NUMBER"] : request.SinchNumber;
            if (string.IsNullOrWhiteSpace(sinchNumber))
            {
                return BadRequest(new { error = "sinchNumber is required when SINCH_NUMBER is not set" });
            }

            if (request.SessionDurationMinutes <= 0)
            {
                return BadRequest(new { error = "sessionDurationMinutes must be greater than zero" });
            }

            var maxDuration = int.TryParse(Configuration["MAX_SESSION_DURATION_MINUTES"], out var parsed) && parsed > 0
                ? parsed
                : 1440;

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

        [Authorize]
        [HttpGet("v1/mask/{sessionId}")]
        public async Task<IActionResult> GetMaskingSession(string sessionId)
        {
            var session = await Context.Cache.Get<MaskingSession>(sessionId);
            if (session == null)
            {
                return NotFound(new { error = "Session not found" });
            }

            if (DateTime.UtcNow > session.ExpiresAt)
            {
                await Context.Cache.Delete(sessionId);
                return NotFound(new { error = "Session expired" });
            }

            return Ok(session);
        }

        [Authorize]
        [HttpDelete("v1/mask/{sessionId}")]
        public async Task<IActionResult> DeleteMaskingSession([FromRoute] string? sessionId)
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

        private static string SessionKey(string? partyNumber, string? sinchNumber) =>
            $"{partyNumber}{sinchNumber}".Replace("+", "");

        private static CallFlow SessionExpired(CommandBuilder builder) =>
            builder.Answer().Say("Sorry, this masking session has expired or does not exist. Please contact support for assistance.").Hangup();
    }

    // ============================================
    // Request/Response Models
    // ============================================

    public class CreateSessionRequest
    {
        public string NumberA { get; set; } = string.Empty;
        public string NumberB { get; set; } = string.Empty;
        /// <summary>The Sinch number your voice service is bound to; the caller supplies it since
        /// the function has no way to look a service's assigned number up on its own.</summary>
        public string SinchNumber { get; set; } = string.Empty;
        public int SessionDurationMinutes { get; set; } = 15; // Default 15 minutes
        public Dictionary<string, object>? Metadata { get; set; }
    }

    public class MaskingSession
    {
        public string ConnectTo { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public Dictionary<string, object> Metadata { get; set; } = new();
    }
}
