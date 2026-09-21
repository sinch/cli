using Microsoft.AspNetCore.Mvc;
using SinchFunctions.Models;
using SinchFunctions.Utils;
using SinchFunctions.Voice.V2;
using System.Text.RegularExpressions;

namespace SinchFunctions
{
    /// <summary>
    /// Sinch Voice callbacks for the Grok (xAI) voice agent bridge.
    ///
    /// A caller dials your Sinch number and Sinch hands the leg straight to Grok:
    ///
    ///   PSTN caller -> Sinch number -> call.incoming -> dial SIP -> sip.voice.x.ai -> Grok agent
    ///
    /// Voice API v2: Sinch delivers call.* events to POST / and the handlers below answer them
    /// with command lists. The v1 ice/ace/pie/dice shape is legacy - see README.md.
    ///
    /// The agent's prompt, voice, tools and languages live in the xAI console and are
    /// attached there to a Direct SIP phone number. This controller decides which calls
    /// reach the agent and what context travels with them.
    ///
    /// Transfers belong to the agent too: escalating to a human is a tool you enable in
    /// the xAI Voice Agent Builder, and xAI issues the SIP REFER itself. See README.md
    /// ("Transfers").
    ///
    /// Grok has no outbound-call API, so this template is inbound only.
    /// See README.md ("Outbound calls").
    /// </summary>
    public class VoiceController : SinchVoiceController
    {
        // xAI bills $0.05 per minute of audio, separately from your Sinch PSTN leg.
        private const decimal XaiAudioUsdPerMinute = 0.05m;

        /// <summary>Bridge the caller and the agent both join, so the audio flows between them.</summary>
        private const string BridgeName = "bridge";

        /// <summary>Name given to the inbound leg, so the agent leg can end it.</summary>
        private const string OriginLeg = "origin";

        /// <summary>Name given to the leg dialled out to Grok.</summary>
        private const string AgentLeg = "agent";

        public VoiceController(
            FunctionContext context,
            IConfiguration configuration,
            ILogger<VoiceController> logger)
            : base(context, configuration, logger)
        {
        }

        /// <summary>
        /// XAI_SIP_NUMBER, the Direct SIP number registered with xAI - only set when that number
        /// differs from the Sinch number callers actually dial. Empty when unset, in which case
        /// the dialled number is used instead. See <see cref="ResolveAgentNumber"/>.
        /// </summary>
        internal static string ConfiguredAgentNumber(IConfiguration configuration) =>
            configuration["XAI_SIP_NUMBER"]?.Trim() ?? string.Empty;

        /// <summary>
        /// The number that identifies which xAI agent answers. xAI routes the INVITE by the
        /// number in the SIP user part, not by agent id, so this has to be the Direct SIP number
        /// registered with xAI. Most deployments register their Sinch number as-is, so
        /// XAI_SIP_NUMBER only needs setting when the two differ; otherwise the number the caller
        /// actually dialled is the right one to use.
        /// </summary>
        internal static string ResolveAgentNumber(IConfiguration configuration, string dialledNumber)
        {
            var configured = ConfiguredAgentNumber(configuration);
            return string.IsNullOrWhiteSpace(configured) ? dialledNumber : configured;
        }

        /// <summary>
        /// Builds the Grok agent's SIP URI for the given agent number, or an empty string if
        /// no agent number is available.
        ///
        /// The "sip:" scheme is required. v2's sip.endpoint carries pattern "^sips?:" and the
        /// platform derives the transport default from the scheme. This is the opposite of v1,
        /// where a scheme on connectSip failed every call with CONGESTION - do not port that
        /// rule across.
        ///
        /// Static so /config in Function.cs reports the address this actually dials rather
        /// than building a second one that drifts from it.
        /// </summary>
        internal static string BuildAgentSipUri(IConfiguration configuration, string agentNumber)
        {
            if (string.IsNullOrWhiteSpace(agentNumber)) return string.Empty;

            var domain = configuration["XAI_SIP_DOMAIN"];
            if (string.IsNullOrWhiteSpace(domain)) domain = "sip.voice.x.ai";

            // 5061 with TLS, and the transport repeated as a URI parameter, is exactly the address the
            // node grok-voice template verified on a live call. xAI's own destination format,
            // "sip:{number}@sip.voice.x.ai;transport=tls", carries no port at all, and the one
            // place port 5060 appears in xAI's docs is unrelated (a Telnyx trunk's *inbound* FQDN
            // setting, not the port Sinch dials xAI on). A live registration reporting sipHost
            // "8.228.120.166:5060" does not complete a call either; only 5061/TLS does.
            var port = configuration["XAI_SIP_PORT"];
            if (string.IsNullOrWhiteSpace(port)) port = "5061";

            var transport = AgentSipTransport(configuration).ToString().ToLowerInvariant();

            return $"sip:{agentNumber}@{domain}:{port};transport={transport}";
        }

        /// <summary>The SIP transport the dial should use - UDP, TCP or TLS. Must match XAI_SIP_PORT.</summary>
        internal static SipTransport AgentSipTransport(IConfiguration configuration) =>
            Enum.TryParse<SipTransport>(configuration["XAI_SIP_TRANSPORT"], ignoreCase: true, out var transport)
                ? transport
                : SipTransport.Tls;

        /// <summary>
        /// Voice v2 handlers. call.incoming bridges the caller to Grok, call.hangup logs the
        /// call and its cost, and every other event answers 204.
        /// </summary>
        protected override CallHandlers Handlers => new()
        {
            Incoming = BridgeToAgent,
            Completed = LogCallEnded
        };

        /// <summary>
        /// ICE is abstract on the base class. This template is v2-only, so it answers 200 and
        /// nothing else - the bridge lives in <see cref="Handlers"/>.
        /// </summary>
        public override Task<IActionResult> Ice([FromBody] IceCallbackModel callbackData) =>
            Task.FromResult<IActionResult>(Ok());

        /// <summary>
        /// call.incoming - a caller reached your Sinch number. Answer, join the bridge, and dial
        /// Grok into it.
        ///
        /// The custom SIP headers ride along with the INVITE and reach xAI as `sip_headers` on
        /// its realtime.call.incoming webhook, which is how the agent gets per-call context
        /// without an API round trip.
        /// </summary>
        private Task<Plan?> BridgeToAgent(WebhookRequest request)
        {
            var callId = request.Call?.CallId ?? string.Empty;
            var caller = EndpointNumber(request.Call?.From);
            var dialled = EndpointNumber(request.Call?.To);
            var agentNumber = ResolveAgentNumber(Configuration, SipUser(dialled));

            if (agentNumber.Length > 0 && !IsValidAgentNumber(agentNumber))
            {
                Logger.LogError("Agent number has unexpected characters, refusing to bridge: {AgentNumber}", agentNumber);
                agentNumber = string.Empty;
            }

            var sipUri = BuildAgentSipUri(Configuration, agentNumber);

            if (sipUri.Length == 0)
            {
                // XAI_SIP_NUMBER is unset and the event carried no dialled number to fall back
                // to - an edge case, since call.incoming should always have one.
                Logger.LogError("No agent number available - set XAI_SIP_NUMBER or check the call.incoming payload");

                return Task.FromResult<Plan?>(new CommandBuilder()
                    .Answer()
                    .Say("This service is not configured yet. Goodbye.")
                    .Hangup()
                    .Build());
            }

            Logger.LogInformation(
                "Bridging call to Grok: CallId={CallId}, From={Cli}, To={To}, AgentNumber={AgentNumber}, SipUri={SipUri}",
                callId, caller, dialled, agentNumber, sipUri);

            var maxDuration = int.TryParse(Configuration["XAI_MAX_CALL_DURATION"], out var parsed)
                ? parsed
                : 1800;

            var agent = Dial.Sip(sipUri, AgentSipTransport(Configuration), new Dictionary<string, string>
            {
                ["X-Sinch-Call-Id"] = callId,
                ["X-Caller-Number"] = caller,
                ["X-Dialed-Number"] = dialled,
            });

            var plan = new CommandBuilder()
                .Answer()
                .BridgeCall(BridgeName)
                .Dial(agent, new DialOptions
                {
                    CallName = AgentLeg,
                    // Present the caller's own number to xAI, as the v1 connectSip cli did. Only
                    // an E.164 phone origin can go here: `from` is a union whose SIP member has a
                    // different shape and both members are additionalProperties:false, so a SIP
                    // address or a withheld "Anonymous" in the phone member is a rejected body and
                    // a failed call. The X- headers carry the raw value either way.
                    From = CallerId(request.Call?.From),
                    MaxDuration = maxDuration,
                    OnAnswer = new CommandBuilder().BridgeCall(BridgeName),
                    // Grok hanging up, or never picking up, ends the caller's leg too. Without
                    // these the caller sits on a bridge with nothing on the other side until
                    // XAI_MAX_CALL_DURATION runs out.
                    EndOnHangup = OriginLeg,
                    EndOnFailure = OriginLeg
                })
                .Build();

            plan.CallName = OriginLeg;

            // The other direction. Teardown does not cascade in v2: EndOnHangup above only covers
            // Grok going away. When the CALLER hangs up nothing ends the SIP leg, so it stays up
            // against sip.voice.x.ai until MaxDuration with xAI billing audio into an empty bridge.
            plan.OnHangup = new CommandBuilder().Hangup(AgentLeg);

            return Task.FromResult<Plan?>(plan);
        }

        /// <summary>
        /// call.hangup / call.failed - the call ended. Log duration and what Grok's share of it
        /// cost.
        ///
        /// Naming OnHangup on the bridged plan detaches the service webhook from that outcome, so
        /// a bridged call may end without reaching here. This still covers the unconfigured path,
        /// which returns no events block.
        /// </summary>
        private Task<Plan?> LogCallEnded(WebhookRequest request)
        {
            // callDurationSeconds is absent while the call is still ongoing.
            var seconds = request.Call?.CallDurationSeconds;

            if (seconds is null)
            {
                Logger.LogWarning(
                    "No call duration on the hangup payload - cost not estimated. CallId={CallId}",
                    request.Call?.CallId);
            }

            Logger.LogInformation(
                "Call ended: Event={Event}, CallId={CallId}, Duration={Duration}s, Result={Result}, Reason={Reason}, EstimatedGrokCostUsd={Cost}",
                request.Event,
                request.Call?.CallId,
                seconds,
                request.Call?.CallResult,
                request.Call?.CallReason,
                seconds is int elapsed ? (elapsed / 60m * XaiAudioUsdPerMinute).ToString("F4") : null);

            return Task.FromResult<Plan?>(null);
        }

        /// <summary>
        /// Pull a dialable number out of a v2 endpoint. `call.from` and `call.to` are endpoint
        /// objects, not bare strings, and only the phone and SIP members carry an address to put
        /// into a SIP header. A SIP endpoint's `Sip.Endpoint` is a full URI, returned as-is here
        /// for use in headers and logs; see <see cref="SipUser"/> for pulling just the routable
        /// part out of it.
        /// </summary>
        private static string EndpointNumber(Voice.V2.Endpoint? endpoint) => endpoint switch
        {
            PhoneEndpoint phone => phone.Phone.Number,
            SipEndpoint sip => sip.Sip.Endpoint,
            _ => string.Empty
        };

        /// <summary>
        /// Pulls the user part out of a SIP URI ("sip:1234@host" -&gt; "1234"). A bare number, or
        /// anything that isn't a sip:/sips: URI, is returned unchanged.
        ///
        /// Needed because the dialled number can itself already be SIP-originated (a SIP trunk
        /// delivering "to" as a URI rather than a phone number); building a new SIP URI straight
        /// from that value would double the scheme and host.
        /// </summary>
        private static string SipUser(string uri)
        {
            var match = Regex.Match(uri?.Trim() ?? string.Empty, @"^sips?:([^@;]+)", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : uri ?? string.Empty;
        }

        /// <summary>
        /// A SIP user part or E.164 number safe to splice into the agent's SIP URI. The dialled
        /// number on an inbound call can come from a SIP trunk peer outside Sinch's control, so
        /// this is validated before use rather than trusted the way a config-supplied override
        /// is - the same reasoning as <see cref="CallerId"/>, applied to the destination instead
        /// of the origin.
        /// </summary>
        private static bool IsValidAgentNumber(string value) =>
            Regex.IsMatch(value, @"^[0-9A-Za-z.+_-]{1,64}$");

        /// <summary>
        /// The dial's `from`, or null when the origin is not an E.164 phone number.
        ///
        /// Only the phone member of the endpoint counts. A SIP origin carries `sip.endpoint`
        /// instead, and a withheld CLI carries something like "Anonymous" - putting either into
        /// Dial.Phone() emits a body the platform rejects, which fails the inbound call.
        /// </summary>
        private static Destination? CallerId(Voice.V2.Endpoint? endpoint)
        {
            var number = (endpoint as PhoneEndpoint)?.Phone.Number;

            return number is not null && Regex.IsMatch(number, @"^\+\d{6,15}$") ? Dial.Phone(number) : null;
        }
    }
}
