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
        /// Report the resolved Grok agent SIP URI, so you can see what the bridge will dial.
        /// GET /config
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
            var sipUri = VoiceController.BuildAgentSipUri(Configuration);
            var configured = sipUri.Length > 0;

            return Ok(new
            {
                status = configured ? "ok" : "unconfigured",
                agentSipUri = configured ? sipUri : null,
                transport = configured
                    ? VoiceController.AgentSipTransport(Configuration).ToString().ToUpperInvariant()
                    : null,
                timestamp = DateTime.UtcNow,
            });
        }
    }
}
