using Microsoft.AspNetCore.Mvc;
using SinchFunctions.AI.ElevenLabs;
using SinchFunctions.Models;
using SinchFunctions.Utils;
using SinchFunctions.Voice.V2;

namespace SinchFunctions
{
    /// <summary>
    /// Voice API v2 call events.
    ///
    /// Both directions end in the same shape: a human leg and an ElevenLabs SIP leg joined on one
    /// bridge. Outbound is placed by POST /call/make in Function.cs; inbound — somebody ringing the
    /// campaign number back — is answered here and bridged to the same agent.
    /// </summary>
    public class VoiceController : SinchVoiceController
    {
        /// <summary>Bridge the inbound caller and the agent leg both join.</summary>
        private const string BridgeName = "bridge";

        /// <summary>Leg name for the ElevenLabs side.</summary>
        private const string AgentLeg = "agent";

        /// <summary>
        /// Leg name for the human side. The webhook response claims it, which is what lets the
        /// agent leg name it in EndOnHangup and EndOnFailure.
        /// </summary>
        private const string HumanLeg = "origin";

        /// <summary>
        /// SIP host ElevenLabs terminates agent calls on. Note the "rtc" — plain
        /// sip.elevenlabs.io is a different host and does not answer.
        /// </summary>
        private const string AgentSipHost = "sip.rtc.elevenlabs.io";

        /// <summary>
        /// Transport for the agent leg, paired with the port in the SIP URI below: ElevenLabs
        /// serves plain SIP on 5060 and TLS on 5061.
        /// </summary>
        private const SipTransport AgentSipTransport = SipTransport.Tcp;

        private readonly AgentState _agentState;

        public VoiceController(
            FunctionContext context,
            IConfiguration configuration,
            ILogger<VoiceController> logger,
            AgentState agentState)
            : base(context, configuration, logger)
        {
            _agentState = agentState;
        }

        /// <summary>
        /// The Sinch number imported into ElevenLabs, in E.164, or null while there is none.
        /// Auto-configuration imports it and records it on startup; ELEVENLABS_SIP_NUMBER names it
        /// by hand when auto-configuration is off.
        /// </summary>
        internal static string? AgentNumber(IConfiguration configuration, AgentState state)
        {
            var number = configuration["ELEVENLABS_SIP_NUMBER"];

            return string.IsNullOrWhiteSpace(number) ? state.PhoneNumber : number.Trim();
        }

        /// <summary>
        /// The ElevenLabs agent as a call destination.
        /// </summary>
        /// <remarks>
        /// ElevenLabs routes an inbound SIP call by the number in the user part, not by agent id:
        /// whichever agent is attached to that number in the ElevenLabs console answers. So
        /// ELEVENLABS_AGENT_ID decides which agent auto-configuration attaches, and this address
        /// decides nothing beyond which number to reach.
        /// </remarks>
        /// <param name="number">The number imported into ElevenLabs, in E.164</param>
        /// <param name="variables">
        /// Per-call facts for the agent. Each one rides the INVITE as an <c>X-</c> SIP header and
        /// reaches the agent prompt as <c>{{sip_&lt;name&gt;}}</c>.
        /// </param>
        /// <exception cref="ArgumentException">If a variable name or value carries a line break</exception>
        internal static Destination AgentEndpoint(
            string number,
            IDictionary<string, object>? variables = null)
        {
            var headers = variables?
                .Where(v => v.Value != null)
                .ToDictionary(
                    v => RejectLineBreaks($"X-{v.Key}"),
                    v => RejectLineBreaks(v.Value.ToString()!));

            return Dial.Sip(
                $"sip:{number}@{AgentSipHost}:5060",
                AgentSipTransport,
                headers is { Count: > 0 } ? headers : null);
        }

        /// <summary>
        /// Rejects CR, LF and NUL. Variables arrive over HTTP and end up as literal SIP protocol
        /// data, so a line break in one would be a header-injection vector.
        /// </summary>
        private static string RejectLineBreaks(string value)
        {
            if (value.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
            {
                throw new ArgumentException("Variable names and values must not contain line breaks.");
            }

            return value;
        }

        protected override CallHandlers Handlers => new()
        {
            Incoming = OnIncoming,
            Completed = OnCompleted
        };

        /// <summary>
        /// call.incoming - answer the caller, join the bridge, and dial the agent into it.
        /// </summary>
        /// <remarks>
        /// EndOnHangup and EndOnFailure on the agent leg name the caller's leg, so either side
        /// going away ends the other rather than leaving a leg talking to nobody.
        /// </remarks>
        private Task<Plan?> OnIncoming(WebhookRequest request)
        {
            var number = AgentNumber(Configuration, _agentState);

            if (string.IsNullOrEmpty(number))
            {
                Logger.LogError(
                    "No ElevenLabs number available - leave ELEVENLABS_AUTO_CONFIGURE on, or set ELEVENLABS_SIP_NUMBER");

                return Task.FromResult<Plan?>(new CommandBuilder()
                    .Answer()
                    .Say("This service is not configured yet. Goodbye.")
                    .Hangup()
                    .Build());
            }

            Logger.LogInformation("Inbound call - bridging to the ElevenLabs agent");

            var plan = new CommandBuilder()
                .Answer()
                .BridgeCall(BridgeName)
                .Dial(AgentEndpoint(number), new DialOptions
                {
                    CallName = AgentLeg,
                    OnAnswer = new CommandBuilder().BridgeCall(BridgeName),
                    EndOnHangup = HumanLeg,
                    EndOnFailure = HumanLeg
                })
                .Build();

            plan.CallName = HumanLeg;

            return Task.FromResult<Plan?>(plan);
        }

        /// <summary>
        /// call.hangup and call.failed. The transcript and the outcome arrive separately, on the
        /// ElevenLabs post-call webhook in Function.cs.
        /// </summary>
        private Task<Plan?> OnCompleted(WebhookRequest request)
        {
            Logger.LogInformation("Call finished: {Event}", request.Event);

            return Task.FromResult<Plan?>(null);
        }

        /// <summary>
        /// Voice v1's ICE callback, still required by the base class. This template is v2 only, so
        /// it acknowledges and does nothing.
        /// </summary>
        public override Task<IActionResult> Ice([FromBody] IceCallbackModel callbackData) =>
            Task.FromResult<IActionResult>(Ok());
    }
}
