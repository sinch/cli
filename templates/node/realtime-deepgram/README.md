# Realtime Voice Agent: Deepgram

A voice agent using Deepgram's Voice Agent API. A single WebSocket orchestrates Nova STT, your choice of LLM, and Aura TTS, with no separate provider integrations needed.

## How it works

```
Phone call
   │  call.incoming  →  voiceWebhook
   ▼
answer → bridgeCall('bridge') → dial STREAM leg into the same bridge
                                     │
                                     ▼
                          wss://<function>/stream  →  Deepgram Agent API
                            ↕ PCM16 16 kHz            ↕ PCM16 16 kHz
```

This runs on Voice API v2. The caller's leg is answered and joined to a bridge, then a second
leg is dialled into that bridge — a `STREAM` endpoint pointed at this function's own `/stream`
WebSocket, at 16 kHz. The two legs are tied together: if the media leg drops or never
connects, the caller's leg ends rather than sitting on a silent bridge, and if the caller hangs
up, the media leg ends with them.

Both Sinch and Deepgram carry PCM16 at 16 kHz as raw binary WebSocket frames, so audio passes
through with zero conversion or resampling. This is the simplest bridge of all three benchmark
templates.

A v2 `STREAM` leg gets a `callId` of its own, minted when the leg is dialled, which no webhook
ever reports. So the `dial` plants `x-call-id` and `x-caller` in the leg's `callHeaders`; those
arrive in the socket's `connect` frame, and the conversation record is filed under the caller's
`callId` — the one `call.hangup` will report at the end of the call.

**Note:** Unlike OpenAI Realtime and Gemini Live (native audio models), Deepgram Agent
internally orchestrates STT → LLM → TTS as separate steps. From your code's perspective it's
still a single WebSocket, but latency characteristics may differ.

## Setup

1. Get a Deepgram API key at [console.deepgram.com](https://console.deepgram.com)
2. Run `sinch functions init realtime-deepgram --name my-agent`
3. Set your `DEEPGRAM_API_KEY` when prompted
4. Edit `assets/knowledge.md` with your business information
5. Edit `assets/customer-prompt.md` to customize the agent's personality
6. Run `npm run dev` to start locally

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `BUSINESS_NAME` | Business name in greetings | (required) |
| `AGENT_NAME` | AI agent name | (required) |
| `DG_STT_MODEL` | STT model | `nova-3` |
| `DG_TTS_VOICE` | TTS voice | `aura-2-thalia-en` |
| `DG_LLM_PROVIDER` | LLM provider | `open_ai` |
| `DG_LLM_MODEL` | LLM model | `gpt-4o-mini` |
| `TIMEZONE` | IANA timezone | `America/Los_Angeles` |
| `ESCALATION_PHONE` | Human transfer number | (optional) |
| `VOICE_SERVICE_ID` | Voice v2 service id, checked against each webhook's `Authorization` header | (optional) |
| `STREAM_URL` | Override the media URL Sinch dials. Derived from `FUNCTION_NAME` + `API_URL` when unset | (optional) |

`STREAM_URL` is what you point at a tunnel for local development. Unset it before deploying —
the platform cannot reach a tunnel host, and the media leg would fail the moment it is dialled.

Webhook signatures are verified once `VOICE_SERVICE_SECRET` is set. Until Sinch exposes that
secret, the runtime logs one warning per process and delivers the event.

### LLM Providers

Deepgram Agent supports multiple LLM backends: `open_ai`, `anthropic`, `google`, `groq`, `aws_bedrock`, `nvidia`. The LLM API key is managed by Deepgram: configure it in your Deepgram console.

### Voices

Many Aura-2 voices available. Examples: **thalia** (default), **apollo**, **athena**, **orion**, **luna**, **aurora**, **helios**. Format: `aura-2-{name}-en`.

## Endpoints

| Path | What it is |
|------|------------|
| `POST /voiceWebhook` | Voice v2 lifecycle events. The runtime routes every `call.*` event here by its event name, whatever URL the platform posts to |
| `WS /stream` | Media socket the `STREAM` leg connects to |
| `GET /conversations` | The last 20 conversation records written to storage |

## Available tools

The agent can: check availability, book tables, take orders, look up/cancel reservations, check hours and menu, save caller preferences, escalate to a human, and hang up.

Edit `function.ts` to add, remove, or modify tools.

## Customization

- **`assets/customer-prompt.md`**: Agent personality and behavior rules
- **`assets/knowledge.md`**: Business facts (hours, menu, location, policies)
- **`function.ts`**: Tool handlers and business logic
