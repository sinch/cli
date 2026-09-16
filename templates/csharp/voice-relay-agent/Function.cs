using SinchFunctions.Utils;
using SinchFunctions.Models;
using SinchFunctions.Voice.V2;
using Microsoft.AspNetCore.Mvc;

namespace SinchFunctions
{
    /// <summary>
    /// Voice Relay AI Chatbot - C# Version
    ///
    /// Port of the developers.sinch.com Voice v2 tutorial "Connect an AI Chatbot (Voice Relay)"
    /// (Python + LangChain) onto Sinch Functions. Voice Relay is the trade opposite of a STREAM
    /// leg: Sinch runs speech-to-text and text-to-speech, and this function only ever exchanges
    /// plain text over the relay WebSocket. The actual relay protocol handling lives in
    /// <see cref="RelayHandler"/>, mapped onto <c>/relay</c> from <see cref="FunctionInit"/> —
    /// this runtime has no WebSocket controller helper yet, only <c>UseWebSockets()</c>.
    /// </summary>
    public class FunctionController : SinchVoiceController
    {
        /// <summary>Bridge the caller and the relay leg meet in.</summary>
        private const string Bridge = "main";

        /// <summary>Name given to the inbound leg, so the call-level OnHangup can end the relay leg.</summary>
        private const string CallerLeg = "caller";

        /// <summary>Name given to the VOICE_RELAY leg this function answers on.</summary>
        private const string RelayLeg = "relay";

        public FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
            : base(context, configuration, logger)
        {
        }

        protected override CallHandlers Handlers => new()
        {
            // Answer the caller into a bridge, then dial this function's own Voice Relay socket
            // into the same bridge. Naming OnAnswer on the dial detaches it from the service
            // webhook for every other outcome of that leg, so busy/reject/timeout/failure fall
            // back to a bare hangup automatically (see CommandBuilder.Dial's defaults) rather
            // than silence. The call-level OnHangup is what ends the relay leg when the caller
            // hangs up first.
            Incoming = _ =>
            {
                var relayUrl = RelayHandler.ResolveRelayUrl(Configuration);
                if (relayUrl == null)
                {
                    Logger.LogError(
                        "Cannot determine relay URL - set RELAY_URL, FUNCTION_URL, or PUBLIC_URL");
                    return Task.FromResult<Plan?>(new CommandBuilder()
                        .Say("Sorry, this service isn't configured correctly. Goodbye.")
                        .Hangup()
                        .Build());
                }

                var relay = Dial.Relay(
                    relayUrl,
                    ttsVoice: Configuration["TTS_VOICE"] ?? "Emma",
                    sttLanguage: Configuration["STT_LANGUAGE"] ?? "en-US",
                    enableInterruptions: true);

                var plan = new CommandBuilder()
                    .Answer()
                    .BridgeCall(Bridge)
                    .Dial(relay, new DialOptions
                    {
                        CallName = RelayLeg,
                        OnAnswer = new CommandBuilder().BridgeCall(Bridge)
                    })
                    .Build();

                plan.CallName = CallerLeg;
                plan.OnHangup = new CommandBuilder().Hangup(RelayLeg);

                return Task.FromResult<Plan?>(plan);
            },

            Completed = request =>
            {
                Logger.LogInformation("Call ended on {Event}", request.Event);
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
