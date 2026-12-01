using OpenAI.Responses;
using Sinch.Conversation;
using Sinch.Conversation.Common;
using Sinch.Conversation.Hooks;
using Sinch.Conversation.Messages.Message;
using Sinch.Conversation.Messages.Send;

namespace SinchFunctions;

/// <summary>RCS appointment reminders and AI chatbot replies, with an SMS fallback and a contacts dashboard.</summary>
public class FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
    : SinchConversationController(context, configuration, logger)
{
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
        var userText = inbound.GetText();
        var contactId = inbound.GetContactId();
        var phone = inbound.GetIdentity();

        if (string.IsNullOrEmpty(userText) || string.IsNullOrEmpty(phone))
        {
            Logger.LogDebug("Ignoring non-text message from {ContactId}", contactId);
            return Ok();
        }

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

        try
        {
            if (_openAI is null) throw new InvalidOperationException("OPENAI_API_KEY not configured");

            var cacheKey = $"openai:response:{contactId}";
            var previousResponseId = await Context.Cache.Get(cacheKey);

            var options = new CreateResponseOptions
            {
                Model = _model,
                Instructions = Configuration["SYSTEM_PROMPT"] ?? "You are a helpful assistant. Be concise and friendly.",
                PreviousResponseId = string.IsNullOrEmpty(previousResponseId) ? null : previousResponseId
            };
            options.InputItems.Add(ResponseItem.CreateUserMessageItem(userText));

            ResponseResult response;
            try
            {
                response = (await _openAI.CreateResponseAsync(options)).Value;
            }
            catch when (!string.IsNullOrEmpty(previousResponseId))
            {
                // Any failure of this call clears the stored response id: a refused id (expired,
                // or from another model), but also a timeout or a 429. The next message then
                // starts a fresh thread instead of failing the same way forever.
                await ForgetResponseIdAsync(cacheKey);
                throw;
            }

            await Context.Cache.Set(cacheKey, response.Id, ttlSeconds: TtlSeconds);
            await Context.Conversation!.Messages.Send(RcsWithSmsFallback(phone, response.GetOutputText()));

            return Ok();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error processing message from {ContactId}", contactId);
            return Ok(new { status = "error", message = ex.Message });
        }
    }

    // Unused callbacks — SinchConversationController already marks these [NonAction].
    public override Task<IActionResult> MessageDelivery(MessageDeliveryReceiptEvent callback)
        => base.MessageDelivery(callback);

    public override Task<IActionResult> EventInbound(InboundEvent callback)
        => base.EventInbound(callback);

    public override Task<IActionResult> ConversationStart(ConversationStartEvent callback)
        => base.ConversationStart(callback);

    public override Task<IActionResult> ConversationStop(ConversationStopEvent callback)
        => base.ConversationStop(callback);

    [Authorize]
    [HttpGet("contacts")]
    public IActionResult Contacts()
    {
        var lines = System.IO.File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "assets", "contacts.csv"));
        var keys = lines[0].Split(',').Select(k => k.Trim()).ToArray();
        var contacts = lines.Skip(1).Select(line =>
        {
            var values = line.Split(',').Select(v => v.Trim()).ToArray();
            return keys.Zip(values, (k, v) => (k, v)).ToDictionary(p => p.k, p => p.v);
        });

        return Ok(new { contacts });
    }

    public record SendReminderRequest(string? Phone, string? Name, string? Time);

    [Authorize]
    [HttpPost("sendReminder")]
    public async Task<IActionResult> SendReminder([FromBody] SendReminderRequest? request)
    {
        if (string.IsNullOrEmpty(request?.Phone) || string.IsNullOrEmpty(request.Name) || string.IsNullOrEmpty(request.Time))
        {
            return BadRequest(new { error = "phone, name, and time are required" });
        }

        var text = $"Hi {request.Name}! Reminder: you have an appointment on {request.Time}. Reply to confirm or reschedule.";
        await Context.Conversation!.Messages.Send(RcsWithSmsFallback(request.Phone, text));

        return Ok(new { status = "sent" });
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

    private SendMessageRequest RcsWithSmsFallback(string phone, string text)
    {
        var request = new SendMessageRequest
        {
            AppId = Configuration["CONVERSATION_APP_ID"]!,
            Message = new AppMessage(new TextMessage(text)),
            Recipient = new Identified
            {
                IdentifiedBy = new IdentifiedBy
                {
                    ChannelIdentities =
                    [
                        new ChannelIdentity { Identity = phone, Channel = new ConversationChannel("RCS") },
                        new ChannelIdentity { Identity = phone, Channel = new ConversationChannel("SMS") }
                    ]
                }
            },
            ChannelPriorityOrder = [new ConversationChannel("RCS"), new ConversationChannel("SMS")]
        };

        if (!string.IsNullOrEmpty(FromNumber))
        {
            request.ChannelProperties = new Dictionary<string, string> { ["SMS_SENDER"] = FromNumber };
        }

        return request;
    }
}
