using OpenAI.Responses;
using Sinch.Conversation.Hooks;

namespace SinchFunctions;

/// <summary>
/// AI-powered Messenger chatbot using OpenAI Responses API.
/// </summary>
public class FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
    : SinchConversationController(context, configuration, logger)
{
    private const string NonTextReply = "Sorry, I can only read text messages right now.";
    private const string ErrorReply = "Sorry, I'm having trouble right now. Please try again in a moment.";

    /// <summary>
    /// How long a message id is remembered so a redelivery is ignored, and how long a conversation's
    /// last OpenAI response id is kept. The Conversation API gives no maximum retry window.
    /// </summary>
    private const int TtlSeconds = 86400;

    private readonly ResponsesClient? _openAI =
        configuration["OPENAI_API_KEY"] is { Length: > 0 } key ? new ResponsesClient(apiKey: key) : null;
    private readonly string _model = configuration["OPENAI_MODEL"] ?? "gpt-6-luna";

    public override async Task<IActionResult> MessageInbound(MessageInboundEvent inbound)
    {
        var contactId = inbound.GetContactId();

        // The Conversation API retries a callback on timeouts and errors, so the same message can
        // arrive twice. Mark it before any OpenAI or send call, so a retry that lands while the first
        // delivery is still waiting on OpenAI is dropped too. Exists-then-Set is not atomic: two
        // deliveries milliseconds apart can both pass.
        var messageId = inbound.Message?.Id;
        if (!string.IsNullOrEmpty(messageId))
        {
            var seenKey = $"conversation:seen:{messageId}";
            if (await Context.Cache.Exists(seenKey))
            {
                Logger.LogDebug("Ignoring duplicate delivery {MessageId}", messageId);
                return Ok();
            }

            await Context.Cache.Set(seenKey, "1", ttlSeconds: TtlSeconds);
        }

        // A button or quick-reply tap arrives as postback data: treat it as what the user said.
        var userText = inbound.GetText() ?? inbound.GetPostbackData();
        if (string.IsNullOrEmpty(userText))
        {
            Logger.LogDebug("Non-text message from {ContactId}", contactId);
            await SendReplySafelyAsync(inbound, NonTextReply, contactId);
            return Ok();
        }

        // One OpenAI thread per sender. Without a contact id, fall back to the channel identity;
        // with neither, reply without memory rather than share one key between senders.
        var cacheKey = ConversationCacheKey(inbound, contactId);
        var previousResponseId = cacheKey is null ? null : await Context.Cache.Get(cacheKey);

        try
        {
            if (_openAI is null) throw new InvalidOperationException("OPENAI_API_KEY not configured");

            var options = new CreateResponseOptions
            {
                Model = _model,
                Instructions = Configuration["SYSTEM_PROMPT"]
                    ?? "You are a helpful customer service assistant. Be concise and friendly.",
                PreviousResponseId = string.IsNullOrEmpty(previousResponseId) ? null : previousResponseId
            };
            options.InputItems.Add(ResponseItem.CreateUserMessageItem(userText));

            ResponseResult response;
            try
            {
                response = (await _openAI.CreateResponseAsync(options)).Value;
            }
            catch when (cacheKey is not null && !string.IsNullOrEmpty(previousResponseId))
            {
                // Any failure of this call clears the stored response id: a refused id (expired,
                // or from another model), but also a timeout or a 429. The next message then
                // starts a fresh thread instead of failing the same way forever.
                await ForgetResponseIdAsync(cacheKey);
                throw;
            }

            if (cacheKey is not null)
            {
                await Context.Cache.Set(cacheKey, response.Id, ttlSeconds: TtlSeconds);
            }

            await Context.Conversation!.Messages.Send(Reply(inbound, response.GetOutputText()));

            return Ok();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error processing message from {ContactId}", contactId);
            await SendReplySafelyAsync(inbound, ErrorReply, contactId);
            return Ok(new { status = "error", message = ex.Message });
        }
    }

    private static string? ConversationCacheKey(MessageInboundEvent inbound, string? contactId)
    {
        if (!string.IsNullOrEmpty(contactId))
        {
            return $"openai:response:{contactId}";
        }

        var channel = inbound.GetChannel();
        var identity = inbound.GetIdentity();
        return !string.IsNullOrEmpty(channel) && !string.IsNullOrEmpty(identity)
            ? $"openai:response:{channel}:{identity}"
            : null;
    }

    private async Task ForgetResponseIdAsync(string cacheKey)
    {
        try
        {
            await Context.Cache.Delete(cacheKey);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to clear the stored OpenAI response id");
        }
    }

    private async Task SendReplySafelyAsync(MessageInboundEvent inbound, string text, string? contactId)
    {
        try
        {
            await Context.Conversation!.Messages.Send(Reply(inbound, text));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to send reply to {ContactId}", contactId);
        }
    }
}
