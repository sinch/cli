using Microsoft.Data.Sqlite;

namespace SinchFunctions
{
    /// <summary>Logs every Voice API v2 call event to SQLite and serves it back through a small polling API and a live dashboard.</summary>
    public class FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
        : SinchVoiceController(context, configuration, logger)
    {
        private string GreetingText => Configuration["GREETING_TEXT"]
            ?? "Thank you for calling. This call is being tracked. Goodbye.";

        public override async Task<IActionResult> OnCall([FromBody] WebhookRequest request)
        {
            await CallEventStore.LogEventAsync(Context, request);
            return await base.OnCall(request);
        }

        protected override CallFlow OnIncoming(Call call, CommandBuilder builder) =>
            builder.Answer().Say(GreetingText).Hangup();

        [HttpGet("dashboard")]
        public IActionResult Dashboard() => Content(DashboardHtml, "text/html");

        [HttpGet("calls")]
        public IActionResult GetCalls() => Ok(new { calls = CallEventStore.ListCalls(Context) });

        [HttpGet("calls/{callId}")]
        public IActionResult GetCall(string callId)
        {
            var events = CallEventStore.ListEventsForCall(Context, callId);
            if (events.Count == 0)
            {
                return NotFound(new { error = $"no events recorded for call \"{callId}\"" });
            }

            return Ok(new { callId, events });
        }

        [HttpGet("events")]
        public IActionResult GetEvents([FromQuery] string? @event, [FromQuery] int? limit)
        {
            var effectiveLimit = limit is > 0 ? Math.Min(limit.Value, 500) : 50;
            return Ok(new { events = CallEventStore.ListEvents(Context, @event, effectiveLimit) });
        }

        private const string DashboardHtml = """
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="UTF-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1.0" />
              <title>Track Call Status</title>
              <style>
                *, *::before, *::after { box-sizing: border-box; margin: 0; padding: 0; }
                body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif; background: #f5f5f7; min-height: 100vh; color: #1a1a2e; }
                header { background: #6E1FF2; padding: 16px 24px; display: flex; align-items: center; justify-content: space-between; }
                header span { color: #fff; font-size: 18px; font-weight: 700; letter-spacing: -0.3px; }
                header small { color: #d9c9ff; font-size: 12px; }
                .container { max-width: 960px; margin: 32px auto; padding: 0 16px; }
                .card { background: #fff; border-radius: 12px; box-shadow: 0 1px 4px rgba(0,0,0,.08); overflow: hidden; }
                table { width: 100%; border-collapse: collapse; font-size: 13px; }
                th, td { text-align: left; padding: 10px 14px; border-bottom: 1px solid #eee; white-space: nowrap; }
                th { background: #faf8ff; color: #555; font-weight: 600; font-size: 12px; text-transform: uppercase; letter-spacing: 0.03em; }
                tr:last-child td { border-bottom: none; }
                .empty { padding: 32px; text-align: center; color: #999; }
                .badge { display: inline-block; padding: 2px 8px; border-radius: 999px; font-size: 11px; font-weight: 600; }
                .badge.completed { background: #e6f9ee; color: #1a9c56; }
                .badge.failed, .badge.no_answer, .badge.rejected, .badge.busy, .badge.cancel { background: #fdeaea; color: #c0392b; }
                .badge.queued, .badge.initiated, .badge.in_progress { background: #eef2ff; color: #4a5cff; }
                .mono { font-family: 'SFMono-Regular', Consolas, monospace; font-size: 12px; color: #555; }
                .refresh { font-size: 12px; color: #888; margin-bottom: 12px; }
              </style>
            </head>
            <body>
              <header>
                <span>Track Call Status</span>
                <small>Sinch Voice API v2</small>
              </header>
              <div class="container">
                <p class="refresh">Auto-refreshes every 5 seconds. Last updated: <span id="updated">never</span></p>
                <div class="card">
                  <table>
                    <thead>
                      <tr>
                        <th>Call ID</th>
                        <th>Direction</th>
                        <th>From</th>
                        <th>To</th>
                        <th>Last event</th>
                        <th>Result</th>
                        <th>Duration (s)</th>
                      </tr>
                    </thead>
                    <tbody id="calls-body">
                      <tr><td colspan="7" class="empty">Loading calls…</td></tr>
                    </tbody>
                  </table>
                </div>
              </div>

              <script>
                function badgeClass(result) {
                  return (result || '').toLowerCase();
                }

                const esc = (v) => String(v).replace(/[&<>"']/g, (ch) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[ch]);
                    async function loadCalls() {
                  try {
                    const res = await fetch('/calls');
                    const { calls } = await res.json();
                    const tbody = document.getElementById('calls-body');

                    if (!calls || calls.length === 0) {
                      tbody.innerHTML = '<tr><td colspan="7" class="empty">No calls recorded yet. Place a call to your Voice service to see it here.</td></tr>';
                    } else {
                      tbody.innerHTML = calls.map((c) => `
                        <tr>
                          <td class="mono">${c.callId != null ? esc(c.callId) : '—'}</td>
                          <td>${c.direction != null ? esc(c.direction) : '—'}</td>
                          <td>${c.fromNumber != null ? esc(c.fromNumber) : '—'}</td>
                          <td>${c.toNumber != null ? esc(c.toNumber) : '—'}</td>
                          <td>${c.lastEvent != null ? esc(c.lastEvent) : '—'}</td>
                          <td>${c.callResult ? `<span class="badge ${badgeClass(c.callResult)}">${esc(c.callResult)}</span>` : '—'}</td>
                          <td>${c.durationSeconds != null ? Number(c.durationSeconds).toFixed(1) : '—'}</td>
                        </tr>
                      `).join('');
                    }

                    document.getElementById('updated').textContent = new Date().toLocaleTimeString();
                  } catch (e) {
                    document.getElementById('calls-body').innerHTML =
                      '<tr><td colspan="7" class="empty">Failed to load calls.</td></tr>';
                  }
                }

                loadCalls();
                setInterval(loadCalls, 5000);
              </script>
            </body>
            </html>
            """;
    }

    /// <summary>Owns the call_events SQLite table: schema, writes, and the reads the polling endpoints serve.</summary>
    internal static class CallEventStore
    {
        private static readonly object SchemaLock = new();
        private static bool _schemaReady;

        private static SqliteConnection OpenConnection(FunctionContext context)
        {
            var connection = new SqliteConnection(context.Database.ConnectionString);
            connection.Open();
            EnsureSchema(connection);
            return connection;
        }

        private static void EnsureSchema(SqliteConnection connection)
        {
            if (_schemaReady) return;

            lock (SchemaLock)
            {
                if (_schemaReady) return;

                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS call_events (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        call_id TEXT,
                        session_id TEXT,
                        event TEXT NOT NULL,
                        from_number TEXT,
                        to_number TEXT,
                        direction TEXT,
                        call_result TEXT,
                        received_at TEXT NOT NULL,
                        raw TEXT NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS idx_call_events_call_id ON call_events (call_id);
                    CREATE INDEX IF NOT EXISTS idx_call_events_event ON call_events (event);
                    """;
                command.ExecuteNonQuery();
                _schemaReady = true;
            }
        }

        public static async Task LogEventAsync(FunctionContext context, WebhookRequest request)
        {
            await using var connection = new SqliteConnection(context.Database.ConnectionString);
            await connection.OpenAsync();
            EnsureSchema(connection);

            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO call_events (call_id, session_id, event, from_number, to_number, direction, call_result, received_at, raw)
                VALUES ($callId, $sessionId, $event, $fromNumber, $toNumber, $direction, $callResult, $receivedAt, $raw)
                """;

            var call = request.Call;
            command.Parameters.AddWithValue("$callId", (object?)call.CallId ?? DBNull.Value);
            command.Parameters.AddWithValue("$sessionId", (object?)call.SessionId ?? DBNull.Value);
            command.Parameters.AddWithValue("$event", request.Event);
            command.Parameters.AddWithValue("$fromNumber", (object?)call.FromNumber ?? DBNull.Value);
            command.Parameters.AddWithValue("$toNumber", (object?)call.ToNumber ?? DBNull.Value);
            command.Parameters.AddWithValue("$direction", call.Direction.ToString());
            command.Parameters.AddWithValue("$callResult", call.CallResult.ToString());
            command.Parameters.AddWithValue("$receivedAt", DateTimeOffset.UtcNow.ToString("O"));
            command.Parameters.AddWithValue("$raw", JsonSerializer.Serialize(request));

            await command.ExecuteNonQueryAsync();
        }

        public static List<Dictionary<string, object?>> ListCalls(FunctionContext context)
        {
            using var connection = OpenConnection(context);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT
                    call_id AS callId,
                    COUNT(*) AS eventCount,
                    MIN(received_at) AS startedAt,
                    MAX(received_at) AS lastEventAt,
                    (julianday(MAX(received_at)) - julianday(MIN(received_at))) * 86400 AS durationSeconds,
                    (SELECT event FROM call_events e2 WHERE e2.call_id = e1.call_id ORDER BY e2.id DESC LIMIT 1) AS lastEvent,
                    (SELECT call_result FROM call_events e2 WHERE e2.call_id = e1.call_id AND e2.call_result IS NOT NULL ORDER BY e2.id DESC LIMIT 1) AS callResult,
                    (SELECT from_number FROM call_events e2 WHERE e2.call_id = e1.call_id AND e2.from_number IS NOT NULL ORDER BY e2.id DESC LIMIT 1) AS fromNumber,
                    (SELECT to_number FROM call_events e2 WHERE e2.call_id = e1.call_id AND e2.to_number IS NOT NULL ORDER BY e2.id DESC LIMIT 1) AS toNumber,
                    (SELECT direction FROM call_events e2 WHERE e2.call_id = e1.call_id AND e2.direction IS NOT NULL ORDER BY e2.id DESC LIMIT 1) AS direction
                FROM call_events e1
                GROUP BY call_id
                ORDER BY MAX(received_at) DESC
                LIMIT 100
                """;

            return ReadRows(command);
        }

        public static List<Dictionary<string, object?>> ListEventsForCall(FunctionContext context, string callId)
        {
            using var connection = OpenConnection(context);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM call_events WHERE call_id = $callId ORDER BY id ASC";
            command.Parameters.AddWithValue("$callId", callId);
            return ReadRows(command);
        }

        public static List<Dictionary<string, object?>> ListEvents(FunctionContext context, string? eventFilter, int limit)
        {
            using var connection = OpenConnection(context);
            using var command = connection.CreateCommand();

            if (!string.IsNullOrEmpty(eventFilter))
            {
                command.CommandText = "SELECT * FROM call_events WHERE event = $event ORDER BY id DESC LIMIT $limit";
                command.Parameters.AddWithValue("$event", eventFilter);
            }
            else
            {
                command.CommandText = "SELECT * FROM call_events ORDER BY id DESC LIMIT $limit";
            }
            command.Parameters.AddWithValue("$limit", limit);

            return ReadRows(command);
        }

        private static List<Dictionary<string, object?>> ReadRows(SqliteCommand command)
        {
            var rows = new List<Dictionary<string, object?>>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var row = new Dictionary<string, object?>();
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
                rows.Add(row);
            }
            return rows;
        }
    }
}
