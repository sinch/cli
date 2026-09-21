using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SinchFunctions.Utils;

namespace SinchFunctions
{
    /// <summary>
    /// Grok Voice Agent (xAI) — HTTP surface.
    ///
    /// The call bridging itself lives in Voice.cs. All this controller adds is a
    /// configuration check, so you can see what the bridge will dial without placing
    /// a call.
    ///
    /// There is deliberately no transfer endpoint here. Escalating to a human is a
    /// tool you enable on the agent in the xAI Voice Agent Builder; xAI issues the SIP
    /// REFER from inside the conversation it is actually having. See README.md
    /// ("Transfers").
    /// </summary>
    [Route("")]
    public class FunctionController : SinchController
    {
        public FunctionController(
            FunctionContext context,
            IConfiguration configuration,
            ILogger<FunctionController> logger)
            : base(context, configuration, logger)
        {
        }

        /// <summary>
        /// Report where the agent number comes from. GET /config
        ///
        /// There is no call in scope here, so this can only report the configured override, not
        /// the SIP URI a given call will actually dial - that depends on the dialled number when
        /// XAI_SIP_NUMBER is unset. See VoiceController.ResolveAgentNumber.
        ///
        /// Named /config, not /health: the runtime maps its own health checks on /health,
        /// /health/ready and /health/live, and a controller route on the same path collides
        /// with them.
        ///
        /// [Authorize] because it is a REST endpoint. The voice webhook is left open — Sinch
        /// signs it with the voice service secret and the runtime verifies that signature itself.
        /// </summary>
        [Authorize]
        [HttpGet("config")]
        public IActionResult GetConfig()
        {
            var configuredNumber = VoiceController.ConfiguredAgentNumber(Configuration);
            var hasOverride = configuredNumber.Length > 0;
            var domain = Configuration["XAI_SIP_DOMAIN"];
            if (string.IsNullOrWhiteSpace(domain)) domain = "sip.voice.x.ai";

            return Ok(new
            {
                status = "ok",
                agentNumber = hasOverride ? configuredNumber : null,
                agentNumberSource = hasOverride ? "XAI_SIP_NUMBER" : "the number the caller dials",
                sipDomain = domain,
                transport = VoiceController.AgentSipTransport(Configuration).ToString().ToUpperInvariant(),
                timestamp = DateTime.UtcNow,
            });
        }
    }
}
