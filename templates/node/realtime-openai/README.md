# Realtime Voice Agent: OpenAI

A voice agent using OpenAI's Realtime API for native audio-in/audio-out with tool calling. Audio flows directly between the caller and OpenAI, with no separate STT or TTS services needed.

Built on Voice API v2: the platform posts every `call.*` event to one webhook, and audio reaches the function over a STREAM leg dialled into the same bridge as the caller.

## How it works

```
call.incoming ──▶ /voiceWebhook ──▶ answer, bridgeCall('bridge'),
                                    dial STREAM leg into the same bridge
                                              │
Phone Call ◀── bridge ──▶ STREAM leg ──▶ /stream ──▶ OpenAI Realtime API
                          PCM16 16kHz              PCM16 24kHz (resampled)
```

`/voiceWebhook` answers the caller, joins them to a bridge and dials this function's own
`/stream` socket into it. Audio is raw PCM16 in both directions; the function resamples
between the leg's 16 kHz and OpenAI's 24 kHz. Tool calls are executed locally and their
results returned to OpenAI.

Both legs end together: the STREAM leg names the caller in `endOnHangup` and `endOnFailure`,
and the call-level `onHangup` hangs up the STREAM leg. The socket closing is what writes the
conversation record — the STREAM leg has its own call ID, so `call.hangup` (which reports the
caller's) has nothing to look one up by. The caller's number reaches the socket as an
`x-caller` call header set when the leg is dialled.

## Setup

1. Get an OpenAI API key with Realtime API access at [platform.openai.com](https://platform.openai.com)
2. Run `sinch functions init realtime-openai --name my-agent`
3. Set your `OPENAI_API_KEY` when prompted
4. Set `VOICE_SERVICE_ID` to the Voice v2 service whose webhook points at this function
5. Edit `assets/knowledge.md` with your business information
6. Edit `assets/customer-prompt.md` to customize the agent's personality
7. Run `npm run dev` to start locally

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `VOICE_SERVICE_ID` | Voice v2 service posting `call.*` events here | (required) |
| `BUSINESS_NAME` | Business name in greetings | (required) |
| `AGENT_NAME` | AI agent name | (required) |
| `OPENAI_MODEL` | Realtime model | `gpt-realtime-2.1-mini` |
| `OPENAI_VOICE` | Voice selection | `coral` |
| `TIMEZONE` | IANA timezone | `America/Los_Angeles` |
| `ESCALATION_PHONE` | Human transfer number | (optional) |

`STREAM_URL` overrides the `wss://` address the STREAM leg is dialled at. It is derived from
`FUNCTION_NAME` and `API_URL` when unset, so a deployed function needs nothing; set it to a
tunnel URL for local development, and unset it again before deploying — the platform cannot
reach a laptop.

## Available tools

The agent can: check availability, book tables, take orders, look up/cancel reservations, check hours and menu, save caller preferences, escalate to a human, and hang up.

Edit `function.ts` to add, remove, or modify tools.

## Customization

- **`assets/customer-prompt.md`**: Agent personality and behavior rules
- **`assets/knowledge.md`**: Business facts (hours, menu, location, policies)
- **`function.ts`**: Tool handlers and business logic
