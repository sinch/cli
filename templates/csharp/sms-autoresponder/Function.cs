using Sinch.Conversation.Hooks;

namespace SinchFunctions;

/// <summary>Automatically replies to inbound SMS or RCS messages with a configurable message set from the dashboard.</summary>
public class FunctionController(
    FunctionContext context,
    IConfiguration configuration,
    ILogger<FunctionController> logger)
    : SinchConversationController(context, configuration, logger)
{
    private const string ReplyCacheKey = "autoresponder:reply";
    private const string DefaultReply = "Thanks for reaching out! This number uses an automated response.";

    /// <summary>
    /// Handle inbound messages from users. Replies with the configured auto-reply text on
    /// whichever channel the message came in on (SMS or RCS).
    /// </summary>
    public override async Task<IActionResult> MessageInbound(MessageInboundEvent inbound)
    {
        var contactId = inbound.GetContactId();
        var text = inbound.GetText();

        if (string.IsNullOrEmpty(text))
        {
            Logger.LogDebug("Ignoring non-text message from {ContactId}", contactId);
            return Ok();
        }

        Logger.LogInformation("Inbound message from {ContactId}", contactId);

        var replyText = await Context.Cache.Get(ReplyCacheKey) ?? DefaultReply;

        // Reply() replies on whichever channel the message came in on (SMS or RCS),
        // setting SMS_SENDER from FROM_NUMBER only when the reply goes out over SMS.
        await Context.Conversation!.Messages.Send(Reply(inbound, replyText));

        Logger.LogInformation("Auto-reply sent to {ContactId}", contactId);

        return Ok(new { status = "ok" });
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

    /// <summary>
    /// Get the current auto-reply message.
    /// </summary>
    [Authorize]
    [HttpGet("config")]
    public async Task<IActionResult> GetConfig()
    {
        var reply = await Context.Cache.Get(ReplyCacheKey) ?? DefaultReply;
        return Ok(new { reply });
    }

    /// <summary>
    /// Update the auto-reply message.
    /// </summary>
    [Authorize]
    [HttpPost("config")]
    public async Task<IActionResult> PostConfig([FromBody] ConfigRequest? request)
    {
        var reply = request?.Reply?.Trim();

        if (string.IsNullOrEmpty(reply))
        {
            return BadRequest(new { error = "reply is required" });
        }

        if (reply.Length > 320)
        {
            return BadRequest(new { error = "reply must be 320 characters or fewer" });
        }

        await Context.Cache.Set(ReplyCacheKey, reply, ttlSeconds: 86400 * 30); // 30 days

        return Ok(new { ok = true, reply });
    }

    public record ConfigRequest(string? Reply);
}
