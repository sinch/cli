# Realtime Voice Agent: OpenAI

A voice agent using OpenAI's GPT-Live API for native audio-in/audio-out with tool calling. Audio flows directly between the caller and OpenAI, with no separate STT or TTS services.

## How it works

`realtimeAgent()` (from `@sinch/functions-runtime`) builds the whole call plan: it answers the
caller, bridges them to a STREAM leg pointed at its own `/stream` WebSocket, and tears both legs
down together — `function.ts` only supplies the business logic: the system prompt, the tools,
and what to do when the call ends. The runtime's OpenAI adapter owns the vendor socket, resampling
between Sinch's audio rate and GPT-Live's own rate, tool dispatch, and barge-in. The prompt and
greeting are plain strings edited directly in `function.ts`. Calls end after 30 minutes unless
`MAX_CALL_DURATION` is set. `function.ts` defines its own `voiceWebhook` incoming handler that logs
the caller's number before handing off to `agent.connect` — the place to add a pre-call lookup or
routing.

## Tools

`check_availability` and `book_table` are declared in `function.ts` — edit them, or add more, to
fit your business. `hangup_call` and, when `TRANSFER_TO` is set, `transfer_to_human` are injected
by `realtimeAgent()` itself, not declared here.

## Endpoints

| Endpoint | Description |
|----------|-------------|
| `POST /voiceWebhook` | Voice API v2 call lifecycle — `call.incoming` answers and dials the `/stream` leg |
| `WEBSOCKET /stream` | Audio leg bridged to the caller and to the GPT-Live session |
| `GET /conversations` | Last 20 saved call transcripts. Protected by Basic Auth or the login page, against the project key/secret or `ADMIN_USER`/`ADMIN_PASSWORD` |
| `GET /dashboard` | Call dashboard — latency, dead air, and outcome for the last 20 saved calls. Same auth as `/conversations` |

## Configuration

| Variable | Description |
|----------|-------------|
| `VOICE_SERVICE_ID` | Voice API v2 service that routes inbound calls to this function. `sinch functions init` picks one; `sinch functions deploy` points its webhook at the deployed function. |
| `TRANSFER_TO` | Phone number the agent transfers to when the caller asks for a person, in E.164. Leave empty to disable transfers. |
| `OPENAI_API_KEY` (secret) | OpenAI API key with GPT-Live access |
| `ADMIN_USER` | Username for `/dashboard` and `/conversations`. Defaults to `admin`. |
| `ADMIN_PASSWORD` (secret) | Password for `/dashboard` and `/conversations`. |

`STREAM_URL` is the WebSocket URL the platform is told to dial. Deployed, it is derived from `FUNCTION_NAME` and `API_URL` and needs no setting. Locally neither is set, so export `STREAM_URL` with the tunnel URL `sinch functions dev` prints — without it `call.incoming` fails with "Cannot determine stream URL".

## Files

- **`function.ts`**: The prompt, greeting, tools, and the `/conversations` handler

## Setup

1. Get an OpenAI API key with GPT-Live access at [platform.openai.com](https://platform.openai.com)
2. Run `sinch functions init realtime-openai --name my-agent` and pick a Voice v2 service when prompted
3. Set your `OPENAI_API_KEY` when prompted
4. Edit the prompt and greeting in `function.ts` to fit your business
5. Run `npm run dev` to start locally
6. Run `sinch functions deploy` — it points the service's webhook at the deployed function
