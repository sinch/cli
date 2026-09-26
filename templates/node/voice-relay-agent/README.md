# Voice Relay AI Chatbot

A voice agent running over Sinch Voice Relay: Sinch does the speech-to-text and text-to-speech, and `realtimeAgent()` drives the LLM as a text loop on top of that connection.

## How it works

`realtimeAgent()` (from `@sinch/functions-runtime`) builds the whole call plan: it answers the
caller and dials the Voice Relay leg, reusing its socket, token handshake, tool dispatch, and
barge-in — `function.ts` only supplies the business logic: the system prompt, the tools, and what
to do when the call ends. With `provider: 'voice-relay'`, `model` names any model served by an OpenAI
Responses-compatible endpoint (OpenAI itself, Azure OpenAI, or a gateway such as OpenRouter or
LiteLLM). The prompt and greeting are plain strings edited directly in `function.ts`. Calls end
after 30 minutes unless `MAX_CALL_DURATION` is set.

## Tools

`check_availability` and `book_table` are declared in `function.ts` — edit them, or add more, to
fit your business. `hangup_call` and, when `TRANSFER_TO` is set, `transfer_to_human` are injected
by `realtimeAgent()` itself, not declared here.

## Endpoints

| Endpoint | Description |
|----------|-------------|
| `POST /voiceWebhook` | Voice API v2 call lifecycle — `call.incoming` answers and dials the Voice Relay leg |
| `WEBSOCKET /stream` | Voice Relay text protocol, owned by the runtime's `realtimeAgent` relay adapter |
| `GET /conversations` | Last 20 saved call transcripts. Protected by Basic Auth or the login page, against the project key/secret or `ADMIN_USER`/`ADMIN_PASSWORD` |
| `GET /dashboard` | Call dashboard — latency, dead air, and outcome for the last 20 saved calls. Same auth as `/conversations` |

## Configuration

| Variable | Description |
|----------|-------------|
| `VOICE_SERVICE_ID` | Voice API v2 service that routes inbound calls to this function. `sinch functions init` picks one; `sinch functions deploy` points its webhook at the deployed function. |
| `TRANSFER_TO` | Phone number the agent transfers to when the caller asks for a person, in E.164. Leave empty to disable transfers. |
| `OPENAI_BASE_URL` | Base URL of an OpenAI-compatible Responses API (for example Azure OpenAI, OpenRouter or LiteLLM). Leave empty to use OpenAI. |
| `MAX_CALL_DURATION` | Optional. Longest a call can last, in seconds. Defaults to 1800 (30 minutes) |
| `OPENAI_API_KEY` (secret) | API key for OpenAI, used for the Responses API text loop |
| `ADMIN_USER` | Username for `/dashboard` and `/conversations`. Defaults to `admin`. |
| `ADMIN_PASSWORD` (secret) | Password for `/dashboard` and `/conversations`. |

## Files

- **`function.ts`**: The prompt, greeting, tools, model, and the `/conversations` handler

## Setup

1. Get an OpenAI API key at [platform.openai.com](https://platform.openai.com)
2. Run `sinch functions init voice-relay-agent --name my-agent` and pick a Voice v2 service when prompted
3. Set your `OPENAI_API_KEY` when prompted
4. Edit the prompt and greeting in `function.ts` to fit your business
5. Run `npm run dev` to start locally
6. Run `sinch functions deploy` — it points the service's webhook at the deployed function
