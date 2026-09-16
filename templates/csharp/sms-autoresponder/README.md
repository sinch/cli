# SMS Autoresponder

Automatically reply to inbound SMS messages using Sinch Conversation API. Includes a web dashboard to set your auto-reply message.

## What it does

- Serves a **web dashboard** at `/dashboard` to configure your auto-reply text
- Receives inbound SMS via `/webhook/conversation` and sends the configured reply back
- Stores the reply in cache (persists across restarts)

> **Note:** the dashboard lives at `/dashboard`, not `/`. The platform runtime always maps
> its own `GET /` landing/health endpoint, so a template can't claim that path itself.

## Setup

### 1. Create a Sinch Conversation API app

1. Go to [Sinch Dashboard](https://dashboard.sinch.com) → Conversation API → Apps
2. Create an app and add an SMS channel with your Sinch number
3. Copy the **App ID**

### 2. Configure your webhook

Point your Conversation App's webhook URL to `https://<your-function-url>/webhook/conversation`.

### 3. Set environment variables

| Variable | Description | Required |
|----------|-------------|----------|
| `CONVERSATION_APP_ID` | Sinch Conversation API App ID (from Dashboard) | Yes |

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

- Open `<your-function-url>/dashboard` in a browser: you'll see the dashboard
- Set your auto-reply message and click **Save reply**
- Send an SMS to your Sinch number: the reply is sent automatically

## Endpoints

| Method | Path | Description |
|--------|------|-------------|
| GET | `/dashboard` | Dashboard |
| GET | `/config` | Get current reply |
| POST | `/config` | Update reply (`{ "reply": "..." }`) |
| POST | `/webhook/conversation` | Conversation API webhook |

## How it works

`SinchConversationController` routes `MESSAGE_INBOUND` events to `MessageInbound()`, which looks up
the configured reply in `Context.Cache` and sends it back with `Context.Conversation!.Messages.Send(Reply(inbound, text))`.
The dashboard and `/config` endpoints are plain controller actions on the same class.

## Security

This template is designed for learning and demos. Before using in production:

- **Protect `/config`**: the POST endpoint that updates your auto-reply has no authentication. Restrict access by checking a shared secret (e.g. add an `ADMIN_TOKEN` env variable and validate it against an `X-Admin-Token` request header).
- **Verify webhook signatures**: add HMAC signature validation to `/webhook/conversation` to prevent forged inbound events. See [Sinch webhook security](https://developers.sinch.com/docs/conversation/callbacks/#validating-callbacks).
