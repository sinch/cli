using System.Net.Http.Headers;
using System.Net.Http.Json;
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
    /// reflect the platform's shipped behavior. If a field ever drifts, the symptom is a silent
    /// or one-sided call — verify against current Voice Relay product documentation.
    /// </remarks>
    public static class RelayHandler
    {
        private static readonly Dictionary<string, string> DefaultModels = new()
        {
            ["openai"] = "gpt-4o-mini",
            ["anthropic"] = "claude-haiku-4-5",
            ["gemini"] = "gemini-2.0-flash",
        };

        /// <summary>
        /// Resolves this function's own <c>/relay</c> WebSocket address.
        ///
        /// <c>Dial.Relay</c> takes a full <c>wss://</c> URL — it does not resolve a bare path
        /// itself, unlike <c>Context.Voice</c>'s own <c>PublicUrl</c> resolution (which only fits
        /// an outbound call). <c>RELAY_URL</c> overrides this for local development (point it at
        /// a tunnel); a deployed function derives it from <c>FUNCTION_URL</c>/<c>PUBLIC_URL</c>,
        /// so nothing needs setting after deploy.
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
        /// Runs the relay protocol loop for one connection. History lives only in this method's
        /// stack and is discarded the moment the socket closes — matching the tutorial's
        /// "history is per-connection and in memory".
        /// </summary>
        public static async Task HandleAsync(WebSocket socket, IConfiguration configuration, ILogger logger)
        {
            var history = new List<(string Role, string Content)>();
            var companyName = configuration["COMPANY_NAME"] ?? "Your Company";
            var greeting = configuration["GREETING"] ?? $"Hello! Thanks for calling {companyName}.";
            var provider = (configuration["LLM_PROVIDER"] ?? "openai").ToLowerInvariant();
            var apiKey = configuration["LLM_API_KEY"];
            var model = configuration["LLM_MODEL"]
                ?? DefaultModels.GetValueOrDefault(provider, DefaultModels["openai"]);
            var systemPrompt = LoadSystemPrompt(companyName);

            using var httpClient = new HttpClient();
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

                    switch (command)
                    {
                        case "connect":
                            await SendAsync(socket, new { command = "answer" });
                            await SendAsync(socket, new { command = "text", text = greeting, isLast = true, isInterruptible = true });
                            history.Add(("assistant", greeting));
                            break;

                        case "text":
                        case "prompt":
                        {
                            var userText = root.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                            if (string.IsNullOrEmpty(userText)) break;
                            history.Add(("user", userText));

                            try
                            {
                                if (string.IsNullOrEmpty(apiKey))
                                {
                                    throw new InvalidOperationException("LLM_API_KEY is not configured");
                                }

                                var reply = await CallLlmAsync(httpClient, provider, apiKey, model, systemPrompt, history);
                                var replyText = string.IsNullOrEmpty(reply)
                                    ? "Sorry, I didn't catch that - could you say it again?"
                                    : reply;
                                history.Add(("assistant", replyText));
                                await SendAsync(socket, new { command = "text", text = replyText, isLast = true, isInterruptible = true });
                            }
                            catch (Exception ex)
                            {
                                logger.LogError(ex, "LLM error");
                                await SendAsync(socket, new
                                {
                                    command = "text",
                                    text = "Sorry, I'm having trouble right now. Could you say that again?",
                                    isLast = true,
                                    isInterruptible = true
                                });
                            }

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
                logger.LogInformation("relay socket closed, history discarded");
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
                }
            }
        }

        private static string LoadSystemPrompt(string companyName)
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "assets", "system_prompt.md");
                return File.ReadAllText(path).Replace("{{COMPANY_NAME}}", companyName);
            }
            catch
            {
                return $"You are a helpful receptionist for {companyName}. Keep replies short and conversational.";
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

        /// <summary>Calls one LLM provider with a plain HttpClient request — no SDKs.</summary>
        private static async Task<string> CallLlmAsync(
            HttpClient httpClient,
            string provider,
            string apiKey,
            string model,
            string systemPrompt,
            List<(string Role, string Content)> history)
        {
            if (provider == "anthropic")
            {
                var body = new
                {
                    model,
                    max_tokens = 1024,
                    system = systemPrompt,
                    messages = history.Select(h => new { role = h.Role, content = h.Content })
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
                req.Headers.Add("x-api-key", apiKey);
                req.Headers.Add("anthropic-version", "2023-06-01");
                req.Content = JsonContent.Create(body);

                using var res = await httpClient.SendAsync(req);
                var text = await res.Content.ReadAsStringAsync();
                if (!res.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException($"Anthropic API error {(int)res.StatusCode}: {text}");
                }

                using var doc = JsonDocument.Parse(text);
                foreach (var block in doc.RootElement.GetProperty("content").EnumerateArray())
                {
                    if (block.GetProperty("type").GetString() == "text")
                    {
                        return block.GetProperty("text").GetString() ?? "";
                    }
                }

                return "";
            }

            if (provider == "gemini")
            {
                var body = new
                {
                    systemInstruction = new { parts = new[] { new { text = systemPrompt } } },
                    contents = history.Select(h => new
                    {
                        role = h.Role == "assistant" ? "model" : "user",
                        parts = new[] { new { text = h.Content } }
                    })
                };
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={apiKey}";

                using var res = await httpClient.PostAsJsonAsync(url, body);
                var text = await res.Content.ReadAsStringAsync();
                if (!res.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException($"Gemini API error {(int)res.StatusCode}: {text}");
                }

                using var doc = JsonDocument.Parse(text);
                return doc.RootElement
                    .GetProperty("candidates")[0]
                    .GetProperty("content")
                    .GetProperty("parts")[0]
                    .GetProperty("text")
                    .GetString() ?? "";
            }

            // Default: OpenAI-compatible chat completions.
            var openAiBody = new
            {
                model,
                messages = new[] { new { role = "system", content = systemPrompt } }
                    .Concat(history.Select(h => new { role = h.Role, content = h.Content }))
            };
            using var openAiReq = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions");
            openAiReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            openAiReq.Content = JsonContent.Create(openAiBody);

            using var openAiRes = await httpClient.SendAsync(openAiReq);
            var openAiText = await openAiRes.Content.ReadAsStringAsync();
            if (!openAiRes.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"OpenAI API error {(int)openAiRes.StatusCode}: {openAiText}");
            }

            using var openAiDoc = JsonDocument.Parse(openAiText);
            return openAiDoc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? "";
        }
    }
}
