using SinchFunctions.AI.Relay;

namespace SinchFunctions
{
    /// <summary>Echoes every caller turn straight back, prefixed with <c>ECHO_PREFIX</c>.</summary>
    public class RelayHandler(IConfiguration configuration, TranscriptStore transcripts, ILogger<RelayHandler> logger)
        : VoiceRelayHandler
    {
        private readonly string _echoPrefix = configuration["ECHO_PREFIX"] ?? "You said:";

        // Greeting has already played by the time this fires; just record it.
        protected override Task OnConnectedAsync()
        {
            var greeting = configuration["GREETING"] ?? "Hello! Thanks for calling.";
            transcripts.Record(Call.Id, new TranscriptLine(DateTime.UtcNow.ToString("O"), "function", greeting, null));
            return Task.CompletedTask;
        }

        protected override async Task OnSpeechAsync(string text)
        {
            var receivedAt = DateTime.UtcNow;
            transcripts.Record(Call.Id, new TranscriptLine(receivedAt.ToString("O"), "caller", text, null));

            var reply = $"{_echoPrefix} {text}";
            await Call.SendAsync(reply);

            transcripts.Record(Call.Id, new TranscriptLine(DateTime.UtcNow.ToString("O"), "function", reply, (int)(DateTime.UtcNow - receivedAt).TotalMilliseconds));
        }

        protected override void OnDigits(string digits) => logger.LogInformation("dtmf: {Digits}", digits);

        protected override void OnInterrupted() => logger.LogInformation("interrupt (barge-in)");

        protected override Task OnEndedAsync(VoiceRelayCallSummary summary)
        {
            logger.LogInformation("relay socket closed for call {CallId}", summary.CallId);
            return Task.CompletedTask;
        }
    }
}
