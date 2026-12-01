# Realtime Voice Agent: ElevenLabs

A voice agent using an ElevenLabs conversational agent. Audio flows between the caller and the ElevenLabs conversation WebSocket; the agent's voice and speech handling run in ElevenLabs.

## How it works

`realtimeAgent()` (from `@sinch/functions-runtime`) builds the whole call plan: it answers the
caller, bridges them to a STREAM leg pointed at its own `/stream` WebSocket, and tears both legs
down together — `function.ts` only supplies the business logic: the system prompt, the tools,
and what to do when the call ends. The runtime's ElevenLabs adapter owns the vendor socket, tool dispatch, and barge-in. The prompt and
greeting are plain strings edited directly in `function.ts`. Calls end after 30 minutes unless
`MAX_CALL_DURATION` is set.

## ElevenLabs agent setup

Create the agent in ElevenLabs before deploying, and set its ID as `ELEVENLABS_AGENT_ID`.

- **Overrides:** in the agent's Security settings, enable overrides for system prompt, first message, language and voice. The function sends its prompt and greeting at the start of each call, and ElevenLabs rejects them otherwise.
- **Audio format:** the format is the agent's own setting. μ-law 8000 Hz for both input and output is recommended; PCM works with conversion in the runtime.
- **Tools:** the function's tools run as ElevenLabs client tools over the conversation WebSocket, and tool schemas cannot be sent over the socket. The runtime (`registerTools`, on by default; set `registerTools: false` under `providerOptions.elevenlabs` in `function.ts` to opt out) creates the function's tools (plus `hangup_call` and `transfer_to_human`) as client tools in your ElevenLabs workspace and attaches them to the agent before each connect. It only adds tools and never removes ones already on the agent. A tool that already exists with the same name is attached as-is, not updated, so changes to its parameters need to be made in ElevenLabs.

## Tools

`check_availability` and `book_table` are declared in `function.ts` — edit them, or add more, to
fit your business. `hangup_call` and, when `TRANSFER_TO` is set, `transfer_to_human` are injected
by `realtimeAgent()` itself, not declared here.

## Endpoints

| Endpoint | Description |
|----------|-------------|
| `POST /voiceWebhook` | Voice API v2 call lifecycle — `call.incoming` answers and dials the `/stream` leg |
| `WEBSOCKET /stream` | Audio leg bridged to the caller and to the ElevenLabs conversation |
| `GET /conversations` | Last 20 saved call transcripts. Protected by Basic Auth or the login page, against the project key/secret or `ADMIN_USER`/`ADMIN_PASSWORD` |
| `GET /dashboard` | Call dashboard — latency, dead air, and outcome for the last 20 saved calls. Same auth as `/conversations` |

## Configuration

| Variable | Description |
|----------|-------------|
| `VOICE_SERVICE_ID` | Voice API v2 service that routes inbound calls to this function. `sinch functions init` picks one; `sinch functions deploy` points its webhook at the deployed function. |
| `TRANSFER_TO` | Phone number the agent transfers to when the caller asks for a person, in E.164. Leave empty to disable transfers. |
| `ELEVENLABS_AGENT_ID` | ID of the ElevenLabs agent that answers calls. |
| `ELEVENLABS_API_KEY` (secret) | ElevenLabs API key that can start conversations with your agent |
| `ADMIN_USER` | Username for `/dashboard` and `/conversations`. Defaults to `admin`. |
| `ADMIN_PASSWORD` (secret) | Password for `/dashboard` and `/conversations`. |

`STREAM_URL` is the WebSocket URL the platform is told to dial. Deployed, it is derived from `FUNCTION_NAME` and `API_URL` and needs no setting. Locally neither is set, so export `STREAM_URL` with the tunnel URL `sinch functions dev` prints — without it `call.incoming` fails with "Cannot determine stream URL".

## Files

- **`function.ts`**: The prompt, greeting, tools, and the `/conversations` handler

## Setup

1. Create an ElevenLabs agent as described above and get an API key — see the [ElevenLabs Agents docs](https://elevenlabs.io/docs/agents-platform/overview)
2. Run `sinch functions init realtime-elevenlabs --name my-agent` and pick a Voice v2 service when prompted
3. Set `ELEVENLABS_AGENT_ID` and `ELEVENLABS_API_KEY` when prompted
4. Edit the prompt and greeting in `function.ts` to fit your business
5. Run `npm run dev` to start locally
6. Run `sinch functions deploy` — it points the service's webhook at the deployed function
