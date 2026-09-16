using SinchFunctions.Utils;
using SinchFunctions.Models;
using SinchFunctions.Voice.V2;
using Microsoft.AspNetCore.Mvc;

namespace SinchFunctions
{
    /// <summary>
    /// Voice Relay Echo — the no-key way to hear Sinch Voice Relay work.
    ///
    /// Zero dependencies, zero external API keys. Answers inbound calls exactly like
    /// <c>voice-relay-agent</c> does — dial this function's own <c>/relay</c> WebSocket as a
    /// VOICE_RELAY leg into a bridge with the caller — but instead of calling an LLM, every
    /// caller turn is echoed straight back. The relay protocol handling and transcript recording
    /// live in <see cref="RelayHandler"/>, mapped onto <c>/relay</c> from
    /// <see cref="FunctionInit"/>.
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
            // Same wiring as voice-relay-agent: answer the caller into a bridge, then dial this
            // function's own Voice Relay socket into the same bridge. Naming OnAnswer on the
            // dial detaches it from the service webhook for every other outcome of that leg, so
            // busy/reject/timeout/failure fall back to a bare hangup automatically rather than
            // silence. The call-level OnHangup ends the relay leg when the caller hangs up first.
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

        /// <summary>GET /dashboard — live transcript dashboard, auto-refreshing every 2s from GET /transcript.</summary>
        [HttpGet("dashboard")]
        public IActionResult Dashboard() => Content(DashboardHtml, "text/html");

        /// <summary>GET /transcript — transcript lines grouped by call, newest call first, with per-call average latency.</summary>
        [HttpGet("transcript")]
        public IActionResult GetTranscript()
        {
            var calls = TranscriptStore.Snapshot().Select(c => c with
            {
                AvgLatencyMs = c.AvgLatencyMs.HasValue ? Math.Round(c.AvgLatencyMs.Value) : null
            });

            return Ok(new { calls });
        }

        /// <summary>Same escaping/refresh pattern as track-call-status's dashboard, inlined here
        /// since the C# runtime has no static-file-serving convention for templates yet.</summary>
        private const string DashboardHtml = """
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="UTF-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1.0" />
              <title>Voice Relay Echo</title>
              <style>
                *, *::before, *::after { box-sizing: border-box; margin: 0; padding: 0; }
                body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif; background: #f5f5f7; min-height: 100vh; color: #1a1a2e; }
                header { background: #6E1FF2; padding: 16px 24px; display: flex; align-items: center; justify-content: space-between; }
                header span { color: #fff; font-size: 18px; font-weight: 700; letter-spacing: -0.3px; }
                header small { color: #d9c9ff; font-size: 12px; }
                .container { max-width: 960px; margin: 32px auto; padding: 0 16px; }
                .refresh { font-size: 12px; color: #888; margin-bottom: 16px; }
                .card { background: #fff; border-radius: 12px; box-shadow: 0 1px 4px rgba(0,0,0,.08); overflow: hidden; margin-bottom: 20px; }
                .card-header { display: flex; align-items: center; justify-content: space-between; padding: 12px 16px; background: #faf8ff; border-bottom: 1px solid #eee; }
                .card-header .call-id { font-family: 'SFMono-Regular', Consolas, monospace; font-size: 12px; color: #333; }
                .card-header .avg-latency { font-size: 12px; font-weight: 600; color: #4a5cff; }
                table { width: 100%; border-collapse: collapse; font-size: 13px; }
                th, td { text-align: left; padding: 8px 14px; border-bottom: 1px solid #eee; }
                th { background: #fff; color: #555; font-weight: 600; font-size: 11px; text-transform: uppercase; letter-spacing: 0.03em; }
                tr:last-child td { border-bottom: none; }
                .empty { padding: 32px; text-align: center; color: #999; }
                .badge { display: inline-block; padding: 2px 8px; border-radius: 999px; font-size: 11px; font-weight: 600; }
                .badge.caller { background: #eef2ff; color: #4a5cff; }
                .badge.function { background: #e6f9ee; color: #1a9c56; }
                .mono { font-family: 'SFMono-Regular', Consolas, monospace; font-size: 12px; color: #555; }
                .latency { text-align: right; color: #888; }
              </style>
            </head>
            <body>
              <header>
                <span>Voice Relay Echo</span>
                <small>Sinch Voice Relay</small>
              </header>
              <div class="container">
                <p class="refresh">Auto-refreshes every 2 seconds. Last updated: <span id="updated">never</span></p>
                <div id="calls">
                  <div class="card"><div class="empty">Loading transcript…</div></div>
                </div>
              </div>

              <script>
                const esc = (v) => String(v).replace(/[&<>"']/g, (ch) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[ch]);

                async function loadTranscript() {
                  try {
                    const res = await fetch('/transcript');
                    const { calls } = await res.json();
                    const container = document.getElementById('calls');

                    if (!calls || calls.length === 0) {
                      container.innerHTML = '<div class="card"><div class="empty">No calls yet. Call your Voice service to hear the echo.</div></div>';
                    } else {
                      container.innerHTML = calls.map((c) => `
                        <div class="card">
                          <div class="card-header">
                            <span class="call-id">${esc(c.callId)}</span>
                            <span class="avg-latency">${c.avgLatencyMs != null ? `Avg latency: ${esc(c.avgLatencyMs)} ms` : 'Avg latency: —'}</span>
                          </div>
                          <table>
                            <thead>
                              <tr><th>Time</th><th>Direction</th><th>Text</th><th>Latency</th></tr>
                            </thead>
                            <tbody>
                              ${c.lines.map((l) => `
                                <tr>
                                  <td class="mono">${esc(new Date(l.timestamp).toLocaleTimeString())}</td>
                                  <td><span class="badge ${esc(l.direction)}">${esc(l.direction)}</span></td>
                                  <td>${esc(l.text)}</td>
                                  <td class="latency">${l.latencyMs != null ? `${esc(l.latencyMs)} ms` : '—'}</td>
                                </tr>
                              `).join('')}
                            </tbody>
                          </table>
                        </div>
                      `).join('');
                    }

                    document.getElementById('updated').textContent = new Date().toLocaleTimeString();
                  } catch (e) {
                    document.getElementById('calls').innerHTML = '<div class="card"><div class="empty">Failed to load transcript.</div></div>';
                  }
                }

                loadTranscript();
                setInterval(loadTranscript, 2000);
              </script>
            </body>
            </html>
            """;
    }
}
