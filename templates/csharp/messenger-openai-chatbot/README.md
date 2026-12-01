# Messenger AI Chatbot (OpenAI)

AI-powered chatbot for Facebook Messenger, WhatsApp, SMS, and other channels using Sinch Conversation API and OpenAI Responses API.

## Why this template

- **One function, every channel**: Conversation API abstracts Messenger, WhatsApp, SMS, and more behind a single webhook, so your AI logic works everywhere
- **Conversation memory without a database**: OpenAI Responses API handles context retention server-side; the conversation continues naturally while the cached response ID lives (24 hours), via `FunctionContext.Cache`
- **C# Conversation patterns**: shows `SinchConversationController` with typed callback handlers, the cleanest way to handle messaging webhooks in .NET

## Prerequisites

1. **Sinch Account** with Conversation API access
2. **Conversation API App** created in Sinch Dashboard
3. **Channel configured** (Facebook Messenger, WhatsApp, etc.)
4. **OpenAI API key**

## Configuration

The platform injects your Sinch project ID and API credentials automatically; you don't need to configure them here.

`sinch functions init` writes the variables below into `appsettings.json`, together with your project IDs, so the project's `.gitignore` keeps that file out of git (the same as `.env` for Node functions). Running locally, an exported variable in your shell overrides `appsettings.json`; see `DEBUGGING.md`.

| Variable | Description | Required |
|----------|-------------|----------|
| `CONVERSATION_APP_ID` | Sinch Conversation API App ID (from Dashboard) | Yes |
| `CONVERSATION_REGION` | Region of your Conversation API app: `US`, `EU` or `BR` (default: `US`) | No |
| `OPENAI_API_KEY` | Your OpenAI API key | Yes (secret) |
| `OPENAI_MODEL` | OpenAI model to use for responses (default: gpt-6-luna) | No |
| `SYSTEM_PROMPT` | System prompt for AI personality (default: "You are a helpful customer service assistant. Be concise and friendly.") | No |
| `FROM_NUMBER` | Your SMS sender number in E.164 format (required for SMS channel only) | No |

To set `OPENAI_API_KEY` for local runs, run `sinch secrets add OPENAI_API_KEY <key>` in the project folder. With a sinch CLI newer than 0.8.2 this also sets the local .NET user-secret; with 0.8.2 or older, also run `dotnet user-secrets set OPENAI_API_KEY <key>`.

## Webhook setup

`sinch functions deploy` creates the Conversation webhook for you, with the signing secret the function checks. Do not add one by hand in the Dashboard: it would be a second webhook without that secret, and its callbacks would be refused.

## How it works

1. User sends message via Messenger/WhatsApp/SMS
2. Sinch Conversation API sends webhook to this function
3. `SinchConversationController` routes to `MessageInbound()` handler
4. Function retrieves previous OpenAI response ID from cache
5. Calls OpenAI Responses API with conversation context
6. Caches new response ID for next message
7. Sends AI response back via Conversation API

## Local development

Deploy once first, then:

```powershell
sinch functions dev --tunnel
```

While it runs, the tunnel points the deployed webhook at your machine, and it points it back when the tunnel closes. You do not change anything in the Sinch Dashboard. A plain `dotnet run` starts without the tunnel; see `DEBUGGING.md` for the tunnel launch profile.

## Customization

### Change AI Personality

Update `SYSTEM_PROMPT` to customize the AI's behavior:

```json
{
  "SYSTEM_PROMPT": "You are a pizza ordering assistant. Help customers place orders and answer questions about the menu."
}
```

### Handle different message types

Override additional handlers in `FunctionController`:

```csharp
public override Task<IActionResult> EventInbound(InboundEvent callback)
{
    // Handle typing indicators, etc.
}

public override Task<IActionResult> ConversationStart(ConversationStartEvent callback)
{
    // Handle new conversation start
}
```

## API reference

- [Sinch Conversation API Callbacks](https://developers.sinch.com/docs/conversation/callbacks/)
- [OpenAI Responses API](https://platform.openai.com/docs/guides/conversation-state)
