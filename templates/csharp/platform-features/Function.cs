using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace SinchFunctions
{
    /// <summary>Note-taking API that writes every note to cache and storage, and counts reads/writes in SQLite.</summary>
    [Route("")]
    public class FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
        : SinchController(context, configuration, logger)
    {
        private const int CacheTtlSeconds = 3600;
        private static readonly Regex KeyPattern = new("^[a-zA-Z0-9_-]{1,64}$", RegexOptions.Compiled);

        [HttpPost("notes")]
        public async Task<IActionResult> CreateNote([FromBody] NoteRequest request)
        {
            if (request is null || string.IsNullOrEmpty(request.Key) || string.IsNullOrEmpty(request.Content))
            {
                return BadRequest(new { error = "key and content are required" });
            }

            if (!KeyPattern.IsMatch(request.Key))
            {
                return BadRequest(new { error = "key must be 1-64 alphanumeric characters, hyphens, or underscores" });
            }

            await Context.Cache.Set($"note:{request.Key}", request.Content, CacheTtlSeconds);
            await Context.Storage.WriteAsync($"notes/{request.Key}.txt", request.Content);
            NoteStats.Increment(Context, request.Key, "writes");

            return StatusCode(201, new { ok = true, key = request.Key });
        }

        [HttpGet("notes")]
        public async Task<IActionResult> GetNote([FromQuery] string? key)
        {
            if (string.IsNullOrEmpty(key) || !KeyPattern.IsMatch(key))
            {
                return BadRequest(new { error = "query parameter \"key\" is required (alphanumeric, hyphens, underscores, max 64)" });
            }

            var content = await Context.Cache.Get($"note:{key}");
            var source = "cache";

            if (content is null)
            {
                if (!await Context.Storage.ExistsAsync($"notes/{key}.txt"))
                {
                    return NotFound(new { error = $"note \"{key}\" not found" });
                }

                content = await Context.Storage.ReadTextAsync($"notes/{key}.txt");
                source = "storage";
                await Context.Cache.Set($"note:{key}", content, CacheTtlSeconds);
            }

            NoteStats.Increment(Context, key, "reads");

            return Ok(new { key, content, source });
        }

        [HttpGet("list")]
        public async Task<IActionResult> ListNotes()
        {
            var files = await Context.Storage.ListAsync("notes/");
            var keys = files.Where(f => f.EndsWith(".txt")).Select(f => f["notes/".Length..^".txt".Length]).ToList();

            return Ok(new { keys, count = keys.Count });
        }

        [HttpGet("stats")]
        public IActionResult Stats() => Ok(new { stats = NoteStats.List(Context) });

        [HttpGet("health")]
        public async Task<IActionResult> Health()
        {
            var cache = await Probe(async () =>
            {
                await Context.Cache.Set("health-probe", "ok", 10);
                var val = await Context.Cache.Get("health-probe");
                await Context.Cache.Delete("health-probe");
                return val == "ok";
            });

            var storage = await Probe(async () =>
            {
                await Context.Storage.WriteAsync("health-probe.txt", "ok");
                var val = await Context.Storage.ReadTextAsync("health-probe.txt");
                await Context.Storage.DeleteAsync("health-probe.txt");
                return val == "ok";
            });

            var database = await Probe(() => Task.FromResult(NoteStats.Probe(Context)));

            var overall = cache.Status == "pass" && storage.Status == "pass" && database.Status == "pass" ? "pass" : "fail";
            var results = new { cache = Body(cache), storage = Body(storage), database = Body(database) };

            return StatusCode(overall == "pass" ? 200 : 503, new { status = overall, results });
        }

        private static async Task<(string Status, double Ms, string? Error)> Probe(Func<Task<bool>> check)
        {
            var start = DateTime.UtcNow;
            try
            {
                var ok = await check();
                return (ok ? "pass" : "fail", (DateTime.UtcNow - start).TotalMilliseconds, null);
            }
            catch (Exception ex)
            {
                return ("fail", (DateTime.UtcNow - start).TotalMilliseconds, ex.Message);
            }
        }

        private static object Body((string Status, double Ms, string? Error) probe) =>
            probe.Error is null
                ? new { status = probe.Status, ms = probe.Ms }
                : new { status = probe.Status, ms = probe.Ms, error = probe.Error };
    }

    public class NoteRequest
    {
        public string? Key { get; set; }
        public string? Content { get; set; }
    }

    internal static class NoteStats
    {
        private static readonly object SchemaLock = new();
        private static bool _schemaReady;

        private static SqliteConnection Open(FunctionContext context)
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
                    CREATE TABLE IF NOT EXISTS stats (
                        key TEXT PRIMARY KEY,
                        reads INTEGER NOT NULL DEFAULT 0,
                        writes INTEGER NOT NULL DEFAULT 0
                    )
                    """;
                command.ExecuteNonQuery();
                _schemaReady = true;
            }
        }

        public static void Increment(FunctionContext context, string key, string column)
        {
            using var connection = Open(context);
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                INSERT INTO stats (key, {column}) VALUES ($key, 1)
                ON CONFLICT(key) DO UPDATE SET {column} = {column} + 1
                """;
            command.Parameters.AddWithValue("$key", key);
            command.ExecuteNonQuery();
        }

        public static List<object> List(FunctionContext context)
        {
            using var connection = Open(context);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT key, reads, writes FROM stats ORDER BY writes DESC";

            using var reader = command.ExecuteReader();
            var rows = new List<object>();
            while (reader.Read())
            {
                rows.Add(new { key = reader.GetString(0), reads = reader.GetInt64(1), writes = reader.GetInt64(2) });
            }

            return rows;
        }

        public static bool Probe(FunctionContext context)
        {
            using var connection = Open(context);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM stats";
            command.ExecuteScalar();
            return true;
        }
    }
}
