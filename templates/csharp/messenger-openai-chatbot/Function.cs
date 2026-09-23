using OpenAI.Responses;
using Sinch.Conversation.Hooks;

namespace SinchFunctions;

/// <summary>
/// AI-powered Messenger chatbot using OpenAI Responses API.
/// </summary>
public class FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
    : SinchConversationController(context, configuration, logger)
{
    private readonly ResponsesClient? _openAI =
        configuration["OPENAI_API_KEY"] is { Length: > 0 } key ? new ResponsesClient(apiKey: key) : null;
    private readonly string _model = configuration["OPENAI_MODEL"] ?? "gpt-4o-mini";

    public override async Task<IActionResult> MessageInbound(MessageInboundEvent inbound)
    {
        var userText = inbound.GetText();
        var contactId = inbound.GetContactId();

        if (string.IsNullOrEmpty(userText))
        {
            Logger.LogDebug("Ignoring non-text message from {ContactId}", contactId);
            return Ok();
        }

        try
        {
            if (_openAI is null) throw new InvalidOperationException("OPENAI_API_KEY not configured");

            var cacheKey = $"openai:response:{contactId}";
            var previousResponseId = await Context.Cache.Get(cacheKey);

            var options = new CreateResponseOptions
            {
                Model = _model,
                Instructions = Configuration["SYSTEM_PROMPT"]
                    ?? "You are a helpful customer service assistant. Be concise and friendly.",
                PreviousResponseId = string.IsNullOrEmpty(previousResponseId) ? null : previousResponseId
            };
            options.InputItems.Add(ResponseItem.CreateUserMessageItem(userText));

            var response = (await _openAI.CreateResponseAsync(options)).Value;
            await Context.Cache.Set(cacheKey, response.Id, ttlSeconds: 86400);
            await Context.Conversation!.Messages.Send(Reply(inbound, response.GetOutputText()));

            return Ok();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error processing message from {ContactId}", contactId);

            try
            {
                await Context.Conversation!.Messages.Send(
                    Reply(inbound, "Sorry, I'm having trouble right now. Please try again in a moment."));
            }
            catch (Exception sendEx)
            {
                Logger.LogError(sendEx, "Failed to send error message to {ContactId}", contactId);
            }

            return Ok(new { status = "error", message = ex.Message });
        }
    }
}
