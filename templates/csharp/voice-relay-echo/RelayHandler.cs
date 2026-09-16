using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace SinchFunctions
{
    /// <summary>
    /// Handles the Voice Relay text protocol on a single WebSocket connection.
    /// </summary>
    /// <remarks>
    /// Not part of the Voice v2 OpenAPI/SVAML contract — only the <c>VOICE_RELAY</c> destination
    /// shape used to dial this socket (<c>endpoint</c>, <c>ttsVoice</c>, <c>sttLanguage</c>,
    /// <c>enableInterruptions</c>, <c>callHeaders</c>) is documented in the spec. The message
    /// names here (<c>connect</c>/<c>answer</c>/<c>text</c>/<c>prompt</c>/<c>interrupt</c>/
    /// <c>dtmf</c>/<c>textPlaybackStart|Stop|Cancel</c>, <c>isLast</c>, <c>isInterruptible</c>)
    /// reflect the platform's shipped behavior, copied from <c>voice-relay-agent</c>. If a field
    /// ever drifts, the symptom is a silent or one-sided call — verify against current Voice
    /// Relay product documentation.
    /// </remarks>
    public static class RelayHandler
    {
        /// <summary>
        /// Resolves this function's own <c>/relay</c> WebSocket address. Copied from
        /// <c>voice-relay-agent</c> verbatim — see that template for the derivation rationale.
        /// </summary>
        public static string? ResolveRelayUrl(IConfiguration configuration)
        {
            var overrideUrl = configuration["RELAY_URL"];
            if (!string.IsNullOrEmpty(overrideUrl)) return overrideUrl;

            var functionUrl = configuration["FUNCTION_URL"] ?? configuration["PUBLIC_URL"];
            if (string.IsNullOrEmpty(functionUrl)) return null;

            var wsBase = functionUrl.Replace("https://", "wss://").Replace("http://", "ws://").TrimEnd('/');
            return $"{wsBase}/relay";
        }

        /// <summary>
        /// Runs the relay protocol loop for one connection. Every caller turn is echoed back
        /// with <c>ECHO_PREFIX</c> prepended and recorded to <see cref="TranscriptStore"/>.
        /// </summary>
        public static async Task HandleAsync(WebSocket socket, IConfiguration configuration, ILogger logger)
        {
            // The relay protocol has no reliable callId on `connect` in every deployment, so
            // fall back to a locally-minted id — good enough for a demo transcript, not for
            // correlating with call records elsewhere.
            var callId = $"call-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";

            var companyName = configuration["COMPANY_NAME"] ?? "Your Company";
            var greeting = configuration["GREETING"] ?? $"Hello! Thanks for calling {companyName}.";
            var echoPrefix = configuration["ECHO_PREFIX"] ?? "You said:";

            var buffer = new byte[8192];

            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    var message = await ReceiveFullMessageAsync(socket, buffer);
                    if (message == null) break;

                    using var doc = JsonDocument.Parse(message);
                    var root = doc.RootElement;
                    var command = root.TryGetProperty("command", out var c) ? c.GetString() : null;
                    if (root.TryGetProperty("callId", out var callIdProp) && callIdProp.GetString() is { Length: > 0 } id)
                    {
                        callId = id;
                    }

                    switch (command)
                    {
                        case "connect":
                            await SendAsync(socket, new { command = "answer" });
                            await SendAsync(socket, new { command = "text", text = greeting, isLast = true, isInterruptible = true });
                            TranscriptStore.Record(callId, new TranscriptLine(
                                DateTime.UtcNow.ToString("O"), "function", greeting, null));
                            break;

                        case "text":
                        case "prompt":
                        {
                            var receivedAt = DateTime.UtcNow;
                            var userText = root.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                            if (string.IsNullOrEmpty(userText)) break;

                            TranscriptStore.Record(callId, new TranscriptLine(
                                receivedAt.ToString("O"), "caller", userText, null));

                            var reply = $"{echoPrefix} {userText}";
                            await SendAsync(socket, new { command = "text", text = reply, isLast = true, isInterruptible = true });

                            var latencyMs = (int)(DateTime.UtcNow - receivedAt).TotalMilliseconds;
                            TranscriptStore.Record(callId, new TranscriptLine(
                                DateTime.UtcNow.ToString("O"), "function", reply, latencyMs));
                            break;
                        }

                        case "interrupt":
                            logger.LogInformation("interrupt (barge-in)");
                            break;

                        case "dtmf":
                            var digits = root.TryGetProperty("digits", out var d) ? d.GetString() : null;
                            logger.LogInformation("dtmf: {Digits}", digits);
                            break;

                        case "textPlaybackStart":
                        case "textPlaybackStop":
                        case "textPlaybackCancel":
                            logger.LogInformation("{Command}", command);
                            break;

                        default:
                            logger.LogInformation("unhandled relay command: {Command}", command);
                            break;
                    }
                }
            }
            catch (WebSocketException ex)
            {
                logger.LogWarning(ex, "relay socket closed unexpectedly");
            }
            finally
            {
                logger.LogInformation("relay socket closed for call {CallId}", callId);
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
                }
            }
        }

        private static async Task<string?> ReceiveFullMessageAsync(WebSocket socket, byte[] buffer)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                ms.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private static Task SendAsync(WebSocket socket, object message)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message));
            return socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
        }
    }
}
