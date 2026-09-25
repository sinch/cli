namespace SinchFunctions
{
    /// <summary>Bridges the caller to <see cref="RestaurantAgent"/> and serves its saved transcripts.</summary>
    public class FunctionController(
        FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger,
        IRealtimeAgent<RestaurantAgent> agent)
        : SinchVoiceController(context, configuration, logger)
    {
        protected override CallFlow OnIncoming(Call call, CommandBuilder builder)
        {
            // A regular handler: log, check the caller, or look them up before handing over to the agent.
            Logger.LogInformation("Incoming call from {From}", call.FromNumber);
            CallStart.Times[call.CallId] = DateTimeOffset.UtcNow;
            return agent.Connect(call, builder);
        }

        /// <summary>Newest first. Keys start with the end time, so key order is call order.</summary>
        [Authorize]
        [HttpGet("/conversations")]
        public async Task<IActionResult> Conversations()
        {
            var files = (await Context.Storage.ListAsync("conversations/")).TakeLast(20).Reverse();
            var conversations = new List<JsonElement>();
            foreach (var file in files)
            {
                try
                {
                    conversations.Add(JsonSerializer.Deserialize<JsonElement>(await Context.Storage.ReadTextAsync(file)));
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "Skipping unreadable transcript {File}", file);
                }
            }
            return Ok(conversations);
        }

        /// <summary>Call dashboard: latency, dead air, and outcome for the last 20 saved calls. Same auth as /conversations.</summary>
        [Authorize]
        [HttpGet("/dashboard")]
        public IActionResult Dashboard([FromServices] Microsoft.AspNetCore.Hosting.IWebHostEnvironment env)
        {
            var html = System.IO.File.ReadAllText(Path.Combine(env.ContentRootPath, "assets", "dashboard.html"));
            return Content(html.Replace("__FUNCTION_NAME__", Configuration["FUNCTION_NAME"] ?? "Sinch Function"), "text/html; charset=utf-8");
        }
    }
}
