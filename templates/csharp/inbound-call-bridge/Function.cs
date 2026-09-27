namespace SinchFunctions
{
    /// <summary>Rings AGENT_NUMBER, then FALLBACK_NUMBER, then gives up — Voice API v2 call forwarding.</summary>
    public class FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
        : SinchVoiceController(context, configuration, logger)
    {
        private const string AgentLeg = "agent";
        private const string FallbackLeg = "fallback";

        protected override CallFlow OnIncoming(Call call, CommandBuilder builder)
        {
            var agentNumber = Configuration["AGENT_NUMBER"]
                ?? throw new InvalidOperationException("AGENT_NUMBER is required");
            var fallbackNumber = Configuration["FALLBACK_NUMBER"];
            var ringTimeout = int.TryParse(Configuration["RING_TIMEOUT"], out var t) ? t : 20;
            var noAnswerText = Configuration["NO_ANSWER_TEXT"]
                ?? "Sorry, nobody is available to take your call right now. Goodbye.";

            CommandBuilder NoAnswer() => new CommandBuilder().Say(noAnswerText).Hangup();

            return builder
                .Answer()
                .Say(Configuration["GREETING_TEXT"] ?? "Thanks for calling. Please hold while we connect you.")
                .DialPhone(agentNumber, new BridgeToOptions
                {
                    LegName = AgentLeg,
                    Timeout = ringTimeout,
                    OnNoAnswer = string.IsNullOrEmpty(fallbackNumber)
                        ? NoAnswer()
                        // A fresh builder does not know the live leg, so name it: the caller.
                        : new CommandBuilder().DialPhone(fallbackNumber, new BridgeToOptions
                        {
                            LiveLeg = CommandBuilder.CallerLegName,
                            LegName = FallbackLeg,
                            Timeout = ringTimeout,
                            OnNoAnswer = NoAnswer()
                        })
                });
        }

        protected override void OnCompleted(string eventName, Call call) =>
            Logger.LogInformation("Call ended on {Event}", eventName);
    }
}
