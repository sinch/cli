namespace SinchFunctions
{
    /// <summary>Books tables for Bella Vista and saves each call's transcript to storage.</summary>
    public class RestaurantAgent(IFunctionStorage storage, IConfiguration configuration, RealtimeAgentInfo agentInfo)
        : RealtimeAgent
    {
        protected override string Prompt =>
            "You are the host at Bella Vista, a small Italian restaurant. Keep replies short and " +
            "conversational, the way a person would speak on the phone. Callers may ask about hours, " +
            "the menu, or want to check availability and book a table — use the tools for that. If a " +
            "caller wants to speak with a person, offer to transfer them. Speak in plain sentences only " +
            "— no markdown, asterisks, or other symbols, since your words are read aloud. Reply in " +
            "English unless the caller clearly speaks another language for more than a word or two. " +
            "Confirm the reservation name with the caller before booking. After booking, read back the " +
            "date, time, party size, and confirmation number, then say goodbye — only end the call " +
            "after that.";

        protected override string Greeting => "Thanks for calling Bella Vista, how can I help?";

        protected override string? EscalationNumber => configuration["TRANSFER_TO"];

        // The key starts with the end time so GET /conversations can list newest first.
        // Field names and shapes here (role as a string, tool/args/result/error, camelCase
        // timing fields) match what the Node templates save, so the shared dashboard.html reads
        // either runtime's records the same way.
        protected override async Task OnEndAsync(RealtimeCallSummary summary)
        {
            var endedAt = DateTimeOffset.UtcNow;
            DateTimeOffset? startedAt = CallStart.Times.TryRemove(summary.CallId, out var t) ? t : null;
            var usage = Call.Usage;
            await storage.WriteAsync(
                $"conversations/{endedAt:yyyyMMdd-HHmmss}-{summary.CallId}.json",
                JsonSerializer.Serialize(
                    new
                    {
                        callId = summary.CallId,
                        provider = agentInfo.Provider,
                        model = agentInfo.Model,
                        startedAt,
                        endedAt,
                        usage = new
                        {
                            inputTokens = usage.InputTokens,
                            outputTokens = usage.OutputTokens,
                            audioSeconds = usage.AudioSeconds,
                        },
                        transcript = summary.Transcript.Select(ToTranscriptJson),
                    },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        }

        private static object ToTranscriptJson(RealtimeTranscriptEntry e) => new
        {
            role = e.Role switch
            {
                RealtimeSpeaker.User => "user",
                RealtimeSpeaker.Agent => "agent",
                RealtimeSpeaker.Tool => "tool",
                _ => e.Role.ToString().ToLowerInvariant(),
            },
            text = e.Text,
            timestamp = e.Timestamp,
            tool = e.ToolName,
            args = e.ToolArguments,
            result = e.ToolResult,
            error = e.ToolError,
            latencyMs = e.LatencyMs,
            totalMs = e.TotalMs,
            delegationMs = e.DelegationMs,
            speechStartAt = e.SpeechStartAt,
            speechEndAt = e.SpeechEndAt,
            playbackStartAt = e.PlaybackStartAt,
            playbackEndAt = e.PlaybackEndAt,
            interrupted = e.Interrupted,
        };

        [AgentTool("Check if a time slot is available for a reservation")]
        public Task<Availability> CheckAvailability(string date, string? time = null, int? partySize = null) =>
            Task.FromResult(new Availability(
                true,
                $"Available on {date}{(time != null ? $" at {time}" : "")}{(partySize != null ? $" for {partySize}" : "")}."));

        [AgentTool("Book a table reservation")]
        public async Task<Booking> BookTable(
            string date, string time, int partySize, string customerName, string? notes = null)
        {
            var confirmationId = $"BK-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():X}";
            await storage.WriteAsync(
                $"bookings/{confirmationId}.json",
                JsonSerializer.Serialize(new { date, time, partySize, customerName, notes }));

            return new Booking(
                true, confirmationId,
                $"Booking confirmed for {customerName} on {date} at {time} ({partySize} guests). Confirmation: {confirmationId}.");
        }
    }

    public record Availability(bool Available, string Message);

    public record Booking(bool Success, string ConfirmationId, string Message);

    /// <summary>Which vendor and model this template's agent runs on — registered once in
    /// <c>Init.cs</c>, matching the same literal the Node version of the template passes to
    /// <c>realtimeAgent()</c>. Saved on every conversation record for the dashboard's cost estimate.</summary>
    public record RealtimeAgentInfo(string Provider, string? Model = null);

    /// <summary>Call start time, keyed by callId — set on OnIncoming so OnEndAsync can save it
    /// alongside the transcript for the dashboard's call-length reporting.</summary>
    public static class CallStart
    {
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> Times = new();
    }
}
