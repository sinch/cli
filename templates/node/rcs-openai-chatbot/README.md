# RCS AI Chatbot (OpenAI)

Send RCS appointment reminders and reply to inbound messages with an AI chatbot. Includes a
dashboard (`public/index.html`), private data (`assets/contacts.csv`), and OpenAI conversation
memory.

Outbound messages go over RCS first and fall back to SMS automatically. Conversation history is
kept server-side by the OpenAI Responses API for 30 days, so the function stores no transcript: it
caches only the last response ID per contact, in `context.cache` with a 24h TTL.

## Endpoints

### GET /

Serves the appointment reminder dashboard from `public/index.html`. The page loads the contact list
from `/contacts` and posts to `/sendReminder` when you click Send Reminder. The runtime serves this
file at `/` only while `LANDING_PAGE_ENABLED` is `false`, which is this template's default. Set it
to `true` and the built-in Sinch landing page takes over `/` instead.

### GET /contacts

No request body. Reads `assets/contacts.csv`, uses the first row as column names, and returns
`200 { "contacts": [{ "name": ..., "phone": ..., "appointment_time": ... }] }`.

### POST /sendReminder

Body: `{ "phone": "+15551234567", "name": "Alice Johnson", "time": "March 15 at 2:00 PM" }`. All
three fields are required; if any is missing the response is `400 { "error": ... }`. Otherwise the
function sends the reminder text to that number through the Conversation API with
`channel_priority_order: ['RCS', 'SMS']` and returns `200 { "status": "sent" }`.

### POST /webhook/conversation

Conversation API callback for inbound messages. The handler is exported as `conversationWebhook`,
which the runtime routes at `/webhook/conversation`.

Body: a Conversation API event. Anything whose `message.direction` is not `TO_APP`, or that carries
no text or no `contact_id`, is acknowledged with `200 {}` and otherwise ignored, so delivery
receipts and other callbacks are harmless. For a real inbound message the function calls OpenAI,
sends the reply back over RCS or SMS, and returns `200 { "status": "ok" }`. Failures are caught and
returned as `200 { "status": "error", "message": ... }` rather than an error status, so the
Conversation API does not retry.

## Prerequisites

1. Sinch account with Conversation API access
2. Conversation API app with RCS and/or SMS channels configured
3. OpenAI API key

## Configuration

| Variable | Description | Required |
|----------|-------------|----------|
| `CONVERSATION_APP_ID` | Sinch Conversation API App ID (from Dashboard) | Yes |
| `OPENAI_API_KEY` | Your OpenAI API key | Yes (secret) |
| `OPENAI_MODEL` | OpenAI model to use for responses | No (default `gpt-4o-mini`) |
| `SYSTEM_PROMPT` | System prompt for AI personality | No (default: "You are a helpful assistant. Be concise and friendly.") |
| `LANDING_PAGE_ENABLED` | Show Sinch landing page at `/` (set to false to serve your own home endpoint) | No (default `false`, which serves the dashboard) |

## Webhook setup

1. Deploy this function: `sinch functions deploy`
2. In Sinch Dashboard, go to your Conversation API app
3. Add a webhook with:
   - Target URL: your function URL + `/webhook/conversation`
   - Triggers: `MESSAGE_INBOUND`

## How it works

1. User sends a message via RCS or SMS
2. Sinch Conversation API posts the event to `/webhook/conversation`
3. Function extracts the text and contact ID from the event
4. Retrieves the previous OpenAI response ID from cache, which is what carries the conversation
   forward
5. Calls the OpenAI Responses API with `previous_response_id` set to that value
6. Caches the new response ID for the next message (24h TTL)
7. Sends the reply back over RCS, falling back to SMS

## Local development

```bash
sinch functions dev --tunnel
```

Configure the tunnel URL as your webhook in Sinch Dashboard.

## Customization

### Change AI personality

Set `SYSTEM_PROMPT` in your `.env`:

```
SYSTEM_PROMPT=You are a pizza ordering assistant. Help customers place orders and answer questions about the menu.
```

### Change channel priority

Edit the `channel_priority_order` array in `function.ts` to prefer different channels:

```typescript
channel_priority_order: ['SMS', 'RCS']  // SMS first, RCS fallback
```

## API reference

- [Sinch Conversation API Callbacks](https://developers.sinch.com/docs/conversation/callbacks/)
- [OpenAI Responses API](https://platform.openai.com/docs/guides/conversation-state)
