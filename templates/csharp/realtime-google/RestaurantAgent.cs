namespace SinchFunctions
{
    /// <summary>Books tables for Bella Vista and saves each call's transcript to storage.</summary>
    public class RestaurantAgent(IFunctionStorage storage, IConfiguration configuration) : RealtimeAgent
    {
        protected override string Prompt =>
            "You are the host at Bella Vista, a small Italian restaurant. Keep replies short and " +
            "conversational, the way a person would speak on the phone. Callers may ask about hours, " +
            "the menu, or want to check availability and book a table — use the tools for that. If a " +
            "caller wants to speak with a person, offer to transfer them.";

        protected override string Greeting => "Thanks for calling Bella Vista, how can I help?";

        protected override string? EscalationNumber => configuration["TRANSFER_TO"];

        // The key starts with the end time so GET /conversations can list newest first.
        protected override async Task OnEndAsync(RealtimeCallSummary summary)
        {
            var endedAt = DateTimeOffset.UtcNow;
            await storage.WriteAsync(
                $"conversations/{endedAt:yyyyMMdd-HHmmss}-{summary.CallId}.json",
                JsonSerializer.Serialize(
                    new { callId = summary.CallId, endedAt, transcript = summary.Transcript },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        }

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
}
