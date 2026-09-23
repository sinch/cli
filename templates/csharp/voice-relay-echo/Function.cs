using SinchFunctions.AI.Relay;

namespace SinchFunctions
{
    /// <summary>Answers inbound calls and bridges them to a Voice Relay leg that echoes every caller turn back.</summary>
    public class FunctionController(
        FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger,
        IVoiceRelay<RelayHandler> relay, TranscriptStore transcripts)
        : SinchVoiceController(context, configuration, logger)
    {
        protected override CallFlow OnIncoming(Call call, CommandBuilder builder) =>
            builder.Answer().DialRelay(relay);

        protected override void OnCompleted(string eventName, Call call) =>
            Logger.LogInformation("Call ended on {Event}", eventName);

        /// <summary>GET /dashboard — live transcript dashboard, auto-refreshing every 2s from GET /transcript.</summary>
        [HttpGet("dashboard")]
        public IActionResult Dashboard() => Content(DashboardHtml, "text/html");

        /// <summary>GET /transcript — transcript lines grouped by call, newest call first, with per-call average latency.</summary>
        [HttpGet("transcript")]
        public IActionResult GetTranscript()
        {
            var calls = transcripts.Snapshot().Select(c => c with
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
