using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SinchFunctions.Runtime;
using SinchFunctions.Utils;

namespace SinchFunctions
{
    /// <summary>
    /// Maps <c>/relay</c> onto <see cref="RelayHandler"/>.
    ///
    /// This runtime has no WebSocket controller helper yet — <c>SinchFunction.cs</c> only calls
    /// <c>UseWebSockets()</c> so raw upgrades are possible — so a voice-relay function maps its
    /// own endpoint here via <c>SinchWebApplication.Use</c> until the runtime grows a proper
    /// helper (mirroring <c>runtime.onWebSocket</c> on the Node side). Copied from
    /// <c>voice-relay-agent</c> verbatim.
    /// </summary>
    public class FunctionInit : ISinchFunctionInit
    {
        public void ConfigureApp(SinchWebApplication app)
        {
            var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("voice-relay-echo.relay");

            app.Use(async (context, next) =>
            {
                if (context.Request.Path == "/relay")
                {
                    if (!context.WebSockets.IsWebSocketRequest)
                    {
                        context.Response.StatusCode = StatusCodes.Status400BadRequest;
                        return;
                    }

                    var socket = await context.WebSockets.AcceptWebSocketAsync();
                    await RelayHandler.HandleAsync(socket, app.Configuration, logger);
                    return;
                }

                await next();
            });
        }
    }
}
