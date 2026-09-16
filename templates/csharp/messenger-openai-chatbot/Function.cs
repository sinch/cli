using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OpenAI.Responses;
using Sinch.Conversation.Hooks;
using SinchFunctions.Utils;

namespace SinchFunctions;

/// <summary>
/// AI-powered Messenger chatbot using OpenAI Responses API.
/// Inherits from SinchConversationController for typed webhook handling.
///
/// Features:
/// - Automatic webhook routing to typed handlers
/// - Conversation memory via OpenAI Responses API (30-day retention)
/// - Response ID caching per contact using FunctionContext.Cache
/// </summary>
public class FunctionController : SinchConversationController
{
    private readonly ResponsesClient? _openAI;
    private readonly string _model;

    public FunctionController(
        FunctionContext context,
        IConfiguration configuration,
        ILogger<FunctionController> logger)
        : base(context, configuration, logger)
    {
        // A missing key must not take down /health or every inbound webhook, so
        // resolve it here and fail per message instead of throwing in the constructor.
        var openAiKey = configuration["OPENAI_API_KEY"];
        _model = configuration["OPENAI_MODEL"] ?? "gpt-4o-mini";
        _openAI = string.IsNullOrEmpty(openAiKey) ? null : new ResponsesClient(apiKey: openAiKey);
    }

    /// <summary>
    /// Handle inbound messages from users.
    /// Called when a user sends a message via Messenger, WhatsApp, SMS, etc.
    /// </summary>
    public override async Task<IActionResult> MessageInbound(MessageInboundEvent inbound)
    {
        // Use extension methods for easy access to nested properties
        var userText = inbound.GetText();
        var contactId = inbound.GetContactId();

        // Only process text messages
        if (string.IsNullOrEmpty(userText))
        {
            Logger.LogDebug("Ignoring non-text message from {ContactId}", contactId);
            return Ok();
        }

        Logger.LogInformation("Message from {ContactId}: {Text}", contactId, userText);

        try
        {
            if (_openAI is null) throw new InvalidOperationException("OPENAI_API_KEY not configured");

            // Get previous response ID for conversation continuity
            var cacheKey = $"openai:response:{contactId}";
            var previousResponseId = await Context.Cache.Get(cacheKey);

            var systemPrompt = Configuration["SYSTEM_PROMPT"]
                ?? "You are a helpful customer service assistant. Be concise and friendly.";

            // Call OpenAI Responses API with conversation memory
            var options = new CreateResponseOptions
            {
                Model = _model,
                Instructions = systemPrompt
            };
            options.InputItems.Add(ResponseItem.CreateUserMessageItem(userText));

            if (!string.IsNullOrEmpty(previousResponseId))
            {
                options.PreviousResponseId = previousResponseId;
            }

            var result = await _openAI.CreateResponseAsync(options);
            var response = result.Value;

            var responseId = response.Id;
            var aiResponse = response.GetOutputText();

            // Cache response ID for next message (24 hour expiry)
            await Context.Cache.Set(cacheKey, responseId, ttlSeconds: 86400);
            Logger.LogInformation("AI response to {ContactId}: {Response}", contactId, aiResponse);

            // Reply using helper method (auto-sets SMS_SENDER from config)
            await Context.Conversation!.Messages.Send(Reply(inbound, aiResponse));

            return Ok(new { status = "ok" });
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error processing message from {ContactId}", contactId);

            // Try to send friendly error message back to user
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

    /// <summary>
    /// Handle delivery receipts (optional).
    /// Called when a message is delivered to the user.
    /// </summary>
    public override Task<IActionResult> MessageDelivery(MessageDeliveryReceiptEvent callback)
    {
        var status = callback.MessageDeliveryReport?.Status?.Value;
        var messageId = callback.MessageDeliveryReport?.MessageId;

        if (Configuration["VERBOSE"] == "true")
        {
            Logger.LogInformation("Message {MessageId} delivery status: {Status}", messageId, status);
        }

        return Task.FromResult<IActionResult>(Ok());
    }

    /// <summary>
    /// Health check endpoint.
    /// </summary>
    [HttpGet("health")]
    public IActionResult Health()
    {
        return Ok(new
        {
            service = "Messenger OpenAI Chatbot",
            status = "running",
            model = Configuration["OPENAI_MODEL"] ?? "gpt-4o-mini"
        });
    }
}
