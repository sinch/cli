# SMS/RCS Autoresponder

Automatically reply to inbound SMS or RCS messages using Sinch Conversation API, replying on
whichever channel the message came in on. Includes a web dashboard to set your auto-reply message.

## What it does

- Serves a **web dashboard** at `/` to configure your auto-reply text
- Receives inbound SMS or RCS via `/webhook/conversation` and sends the configured reply back on
  the same channel
- Stores the reply in cache (persists across restarts)

## Setup

### 1. Create a Sinch Conversation API app

1. Go to [Sinch Dashboard](https://dashboard.sinch.com) → Conversation API → Apps
2. Create an app and add an SMS and/or RCS channel with your Sinch number
3. Copy the **App ID**

### 2. Configure your webhook

Point your Conversation App's webhook URL to `https://<your-function-url>/webhook/conversation`.

### 3. Set environment variables

| Variable | Description | Required |
|----------|-------------|----------|
| `CONVERSATION_APP_ID` | Sinch Conversation API App ID (from Dashboard) | Yes |
| `FROM_NUMBER` | Your SMS sender number in E.164 format (used only when replying over SMS) | No |

Add to `appsettings.json` (or your local override):
```json
{
  "CONVERSATION_APP_ID": "<your-app-id>"
}
```

### 4. Deploy

```bash
sinch functions deploy
```

## Usage

- Open `<your-function-url>/` in a browser: you'll see the dashboard
- Set your auto-reply message and click **Save reply**
- Send an SMS or RCS message to your Sinch number: the reply is sent back automatically on the same channel

## Endpoints

| Method | Path | Description |
|--------|------|-------------|
| GET | `/` | Dashboard (`public/index.html`) |
| GET | `/config` | Get current reply |
| POST | `/config` | Update reply (`{ "reply": "..." }`) |
| POST | `/webhook/conversation` | Conversation API webhook (SMS or RCS) |

## How it works

`SinchConversationController` routes `MESSAGE_INBOUND` events to `MessageInbound()`, which looks up
the configured reply in `Context.Cache` and sends it back with `Context.Conversation!.Messages.Send(Reply(inbound, text))`.
`Reply()` replies on whichever channel the inbound message came in on (SMS or RCS), so no branching
is needed in the handler. The dashboard is a static `public/index.html` served by the runtime at
`/`; it fetches and saves the reply through the `/config` endpoints below.

## Security

This template is designed for learning and demos. Before using in production:

- **Protect `/config`**: the POST endpoint that updates your auto-reply has no authentication. Restrict access by checking a shared secret (e.g. add an `ADMIN_TOKEN` env variable and validate it against an `X-Admin-Token` request header).
- **Verify webhook signatures**: add HMAC signature validation to `/webhook/conversation` to prevent forged inbound events. See [Sinch webhook security](https://developers.sinch.com/docs/conversation/callbacks/#validating-callbacks).
