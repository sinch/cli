using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Sinch.Conversation.Hooks;
using SinchFunctions.Utils;

namespace SinchFunctions;

/// <summary>
/// Automatically replies to inbound SMS (and other Conversation API channels) with a
/// configurable message. Ships a small web dashboard at "/" to set the reply text.
///
/// Inherits from SinchConversationController for typed webhook handling.
/// </summary>
public class FunctionController(
    FunctionContext context,
    IConfiguration configuration,
    ILogger<FunctionController> logger)
    : SinchConversationController(context, configuration, logger)
{
    private const string ReplyCacheKey = "autoresponder:reply";
    private const string DefaultReply = "Thanks for texting! This number uses an automated response.";

    /// <summary>
    /// Handle inbound messages from users. Replies with the configured auto-reply text.
    /// </summary>
    /// <remarks>
    /// [NonAction]: SinchConversationController's callback methods have no HTTP attribute of
    /// their own, so MVC's attribute routing binds each of them to the controller's "" route
    /// for every verb — including GET. Overriding them here is the only way to keep that route
    /// from colliding with our own GET "/" dashboard (see the other [NonAction] overrides below).
    /// </remarks>
    [NonAction]
    public override async Task<IActionResult> MessageInbound(MessageInboundEvent inbound)
    {
        var contactId = inbound.GetContactId();
        var text = inbound.GetText();

        if (string.IsNullOrEmpty(text))
        {
            Logger.LogDebug("Ignoring non-text message from {ContactId}", contactId);
            return Ok();
        }

        Logger.LogInformation("Inbound SMS from {ContactId}", contactId);

        var replyText = await Context.Cache.Get(ReplyCacheKey) ?? DefaultReply;

        await Context.Conversation!.Messages.Send(Reply(inbound, replyText));

        Logger.LogInformation("Auto-reply sent to {ContactId}", contactId);

        return Ok(new { status = "ok" });
    }

    // Unused callbacks — [NonAction] for the same reason as MessageInbound above.
    [NonAction]
    public override Task<IActionResult> MessageDelivery(MessageDeliveryReceiptEvent callback)
        => base.MessageDelivery(callback);

    [NonAction]
    public override Task<IActionResult> EventInbound(InboundEvent callback)
        => base.EventInbound(callback);

    [NonAction]
    public override Task<IActionResult> ConversationStart(ConversationStartEvent callback)
        => base.ConversationStart(callback);

    [NonAction]
    public override Task<IActionResult> ConversationStop(ConversationStopEvent callback)
        => base.ConversationStop(callback);

    /// <summary>
    /// Dashboard: view and update the auto-reply message.
    /// </summary>
    /// <remarks>
    /// Served at "/dashboard" rather than "/": the platform runtime always maps its own
    /// GET "/" landing/health endpoint (SinchWebApplication.ConfigureApp), so a template
    /// route claiming "/" throws AmbiguousMatchException. There is no supported way to
    /// override or remove that endpoint from a template.
    /// </remarks>
    [HttpGet("dashboard")]
    public async Task<IActionResult> Index()
    {
        var currentReply = await Context.Cache.Get(ReplyCacheKey) ?? DefaultReply;

        var html = $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="UTF-8">
              <meta name="viewport" content="width=device-width, initial-scale=1.0">
              <title>SMS Autoresponder</title>
              <style>
                *, *::before, *::after { box-sizing: border-box; margin: 0; padding: 0; }
                body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif; background: #f5f5f7; min-height: 100vh; }
                header { background: #6E1FF2; padding: 16px 24px; display: flex; align-items: center; gap: 12px; }
                header svg { width: 28px; height: 28px; }
                header span { color: #fff; font-size: 18px; font-weight: 700; letter-spacing: -0.3px; }
                .container { max-width: 560px; margin: 48px auto; padding: 0 16px; }
                h1 { font-size: 22px; font-weight: 700; color: #1a1a2e; margin-bottom: 4px; }
                .subtitle { color: #666; font-size: 14px; margin-bottom: 32px; }
                .card { background: #fff; border-radius: 12px; padding: 24px; box-shadow: 0 1px 4px rgba(0,0,0,.08); }
                label { display: block; font-size: 13px; font-weight: 600; color: #444; margin-bottom: 8px; }
                textarea { width: 100%; border: 1.5px solid #e0e0e0; border-radius: 8px; padding: 12px; font-size: 14px; line-height: 1.5; resize: vertical; min-height: 100px; transition: border-color .2s; font-family: inherit; }
                textarea:focus { outline: none; border-color: #6E1FF2; }
                .btn { display: inline-block; margin-top: 16px; padding: 10px 24px; background: #6E1FF2; color: #fff; border: none; border-radius: 8px; font-size: 14px; font-weight: 600; cursor: pointer; transition: background .2s; }
                .btn:hover { background: #5a18cc; }
                .status { margin-top: 12px; font-size: 13px; color: #22c55e; display: none; }
                .status.error { color: #ef4444; }
                .tip { margin-top: 20px; font-size: 12px; color: #888; padding: 10px 14px; background: #f8f4ff; border-radius: 8px; border-left: 3px solid #6E1FF2; }
              </style>
            </head>
            <body>
              <header>
                <svg viewBox="0 0 32 32" fill="none" xmlns="http://www.w3.org/2000/svg">
                  <rect width="32" height="32" rx="6" fill="white" fill-opacity="0.2"/>
                  <path d="M8 10h16M8 16h10M8 22h12" stroke="white" stroke-width="2.5" stroke-linecap="round"/>
                </svg>
                <span>Sinch Functions</span>
              </header>
              <div class="container">
                <h1>SMS Autoresponder</h1>
                <p class="subtitle">Set your automatic reply for incoming SMS messages.</p>
                <div class="card">
                  <label for="reply">Auto-reply message</label>
                  <textarea id="reply" placeholder="Enter your auto-reply...">{{WebUtility.HtmlEncode(currentReply)}}</textarea>
                  <button class="btn" onclick="save()">Save reply</button>
                  <p class="status" id="status"></p>
                  <p class="tip">Incoming SMS messages will receive this reply automatically via Sinch Conversation API.</p>
                </div>
              </div>
              <script>
                async function save() {
                  const text = document.getElementById('reply').value.trim();
                  const status = document.getElementById('status');
                  if (!text) { showStatus('Please enter a reply message.', true); return; }
                  try {
                    const res = await fetch('/config', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ reply: text }) });
                    if (res.ok) showStatus('Reply saved!'); else showStatus('Error saving reply.', true);
                  } catch { showStatus('Network error.', true); }
                }
                function showStatus(msg, isError) {
                  const el = document.getElementById('status');
                  el.textContent = msg;
                  el.className = 'status' + (isError ? ' error' : '');
                  el.style.display = 'block';
                  setTimeout(() => { el.style.display = 'none'; }, 3000);
                }
              </script>
            </body>
            </html>
            """;

        return Content(html, "text/html");
    }

    /// <summary>
    /// Get the current auto-reply message.
    /// </summary>
    [HttpGet("config")]
    public async Task<IActionResult> GetConfig()
    {
        var reply = await Context.Cache.Get(ReplyCacheKey) ?? DefaultReply;
        return Ok(new { reply });
    }

    /// <summary>
    /// Update the auto-reply message.
    /// </summary>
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
