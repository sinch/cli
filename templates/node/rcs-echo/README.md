# RCS Echo

The smallest two-way conversation: the function replies to every inbound message with
`You said: <your text>`, on the channel the message came in on (RCS, SMS or any other channel on
your Conversation API app). No AI, no extra dependencies.

## Setup

1. Create a Conversation API app in the [Sinch Dashboard](https://dashboard.sinch.com) and add an
   RCS channel (the RCS test sender works). Copy the **App ID**.
2. Set `CONVERSATION_APP_ID` in `.env`:
   ```
   CONVERSATION_APP_ID=<your-app-id>
   ```
   Coming from `sinch onboard rcs`, this is already filled in.
3. Deploy:
   ```bash
   sinch functions deploy
   ```
4. Point your Conversation app's webhook at `https://<your-function-url>/webhook/conversation`.

## Try it

Message your RCS test sender. It answers `You said: <what you sent>`.

## Endpoints

| Method | Path | Description |
|--------|------|-------------|
| POST | `/webhook/conversation` | Conversation API webhook, echoes the inbound text |

## Security

This template is for learning and demos. Before production, verify webhook signatures on
`/webhook/conversation`. See [Sinch webhook security](https://developers.sinch.com/docs/conversation/callbacks/#validating-callbacks).
