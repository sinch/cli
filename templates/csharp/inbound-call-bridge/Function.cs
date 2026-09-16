using SinchFunctions.Models;
using SinchFunctions.Utils;
using SinchFunctions.Voice.V2;
using Microsoft.AspNetCore.Mvc;

namespace SinchFunctions
{
    /// <summary>
    /// Inbound Call Bridge Template - C# Version
    ///
    /// Ports two developers.sinch.com Voice API v2 tutorials into one function:
    /// "Handle Inbound PSTN Calls" (answer, greet, dial an agent) and "Call Forwarding" (retry a
    /// second number when the first one never connects).
    ///
    /// Flow on call.incoming:
    ///   1. Answer the caller and say GREETING_TEXT.
    ///   2. Caller joins the "agent" bridge (created on first reference).
    ///   3. Dial AGENT_NUMBER, caller id = the Sinch number that was called.
    ///      - OnAnswer: the agent leg joins the "agent" bridge too - caller and agent connected.
    ///      - OnBusy / OnReject / OnTimeout / OnFailure: dial FALLBACK_NUMBER instead, into the
    ///        same bridge, with its own copy of all four outcomes.
    ///   4. If FALLBACK_NUMBER also never connects (or isn't configured): say NO_ANSWER_TEXT and
    ///      hang up.
    ///
    /// Naming any one outcome on a Dial detaches the service webhook from all six, so every dial
    /// below names OnAnswer plus all four failure outcomes explicitly.
    ///
    /// No transfer endpoint here: the C# runtime has no equivalent of the Node client's
    /// `transfer` helper yet, so this template stays call-handling only. See README.md.
    /// </summary>
    public class FunctionController : SinchVoiceController
    {
        private const string Bridge = "agent";
        private const string AgentLeg = "agent";
        private const string FallbackLeg = "fallback";

        public FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
            : base(context, configuration, logger)
        {
        }

        private static string EndpointNumber(SinchFunctions.Voice.V2.Endpoint? endpoint) =>
            (endpoint as PhoneEndpoint)?.Phone.Number ?? string.Empty;

        private static CommandBuilder NoAnswer(string noAnswerText) =>
            new CommandBuilder().Say(noAnswerText).Hangup();

        protected override CallHandlers Handlers => new()
        {
            Incoming = request =>
            {
                var agentNumber = Configuration["AGENT_NUMBER"]
                    ?? throw new InvalidOperationException("AGENT_NUMBER is required");
                var fallbackNumber = Configuration["FALLBACK_NUMBER"];
                var ringTimeout = int.TryParse(Configuration["RING_TIMEOUT"], out var t) ? t : 20;
                var greetingText = Configuration["GREETING_TEXT"]
                    ?? "Thanks for calling. Please hold while we connect you.";
                var noAnswerText = Configuration["NO_ANSWER_TEXT"]
                    ?? "Sorry, nobody is available to take your call right now. Goodbye.";

                var sinchNumber = EndpointNumber(request.Call.To);

                // Same shape for both dials: connect on answer, give up (or move on) on
                // everything else. SVAML has no references, so the fallback outcomes are their
                // own copy rather than a pointer back at this one.
                CommandBuilder FallbackFlow() => new CommandBuilder()
                    .Dial(fallbackNumber!, new DialOptions
                    {
                        CallName = FallbackLeg,
                        From = sinchNumber,
                        Timeout = ringTimeout,
                        OnAnswer = new CommandBuilder().BridgeCall(Bridge),
                        OnBusy = NoAnswer(noAnswerText),
                        OnReject = NoAnswer(noAnswerText),
                        OnTimeout = NoAnswer(noAnswerText),
                        OnFailure = NoAnswer(noAnswerText)
                    });

                // No fallback configured: the agent's four failure outcomes go straight to
                // NO_ANSWER_TEXT.
                CommandBuilder OnAgentFailure() =>
                    string.IsNullOrEmpty(fallbackNumber) ? NoAnswer(noAnswerText) : FallbackFlow();

                return Task.FromResult<Plan?>(new CommandBuilder()
                    .Answer()
                    .Say(greetingText)
                    .BridgeCall(Bridge)
                    .Dial(agentNumber, new DialOptions
                    {
                        CallName = AgentLeg,
                        From = sinchNumber,
                        Timeout = ringTimeout,
                        OnAnswer = new CommandBuilder().BridgeCall(Bridge),
                        OnBusy = OnAgentFailure(),
                        OnReject = OnAgentFailure(),
                        OnTimeout = OnAgentFailure(),
                        OnFailure = OnAgentFailure()
                    })
                    .Build());
            },

            Completed = request =>
            {
                Logger.LogInformation("Call ended on {Event}", request.Event);
                return Task.FromResult<Plan?>(null);
            },

            Fallback = request =>
            {
                Logger.LogWarning("Unhandled voice event {Event} for call {CallId}",
                    request.Event, request.Call.CallId);
                return Task.FromResult<Plan?>(null);
            }
        };

        /// <summary>
        /// ICE - the Voice v1 incoming call callback, still required by the base class.
        /// This function is v2-only, so it answers 200 and does nothing.
        /// </summary>
        public override Task<IActionResult> Ice([FromBody] IceCallbackModel callbackData) =>
            Task.FromResult<IActionResult>(Ok());
    }
}
