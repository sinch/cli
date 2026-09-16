# Realtime Voice Agent: Google Gemini

A voice agent using Google's Gemini Live API for native audio-in/audio-out with tool calling. Audio flows directly between the caller and Gemini. No separate STT or TTS services needed.

## How it works

Inbound calls arrive on Voice API v2 as a `call.incoming` webhook. The reply is one plan:

```
call.incoming ─▶ answer
                 bridgeCall('bridge')
                 dial STREAM wss://…/stream  ─▶ onAnswer: bridgeCall('bridge')
                   16 kHz PCM16                  endOnHangup / endOnFailure: caller leg
```

Both legs sit on the same bridge, so the audio path is:

```
Phone call → caller leg ─┤ bridge ├─ STREAM leg → /stream → This function ↔ Gemini Live API
                                                  PCM16 16kHz          16kHz in / 24kHz out
```

Input audio from Sinch is 16kHz PCM16, Gemini's native format, so no resampling is needed. Output from Gemini is 24kHz and gets downsampled to 16kHz for Sinch.

On the socket the platform sends a JSON `connect` frame, the function replies `{"command":"answer"}`, and raw PCM16 frames flow in both directions after that. The STREAM leg has its own `callId`, so the caller's id is planted in `callHeaders` at dial time and read back off the `connect` frame — that is what keeps one conversation record per call.

## Setup

1. Get a Google AI API key at [ai.google.dev](https://ai.google.dev)
2. Run `sinch functions init realtime-google --name my-agent` and pick a Voice v2 service when prompted
3. Set your `GOOGLE_API_KEY` when prompted
4. Edit `assets/knowledge.md` with your business information
5. Edit `assets/customer-prompt.md` to customize the agent's personality
6. Run `npm run dev` to start locally
7. Run `sinch functions deploy` — it points the service's webhook at the deployed function

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `VOICE_SERVICE_ID` | Voice v2 service that routes inbound calls here | (required) |
| `BUSINESS_NAME` | Business name in greetings | (required) |
| `AGENT_NAME` | AI agent name | (required) |
| `GEMINI_MODEL` | Gemini Live model | `gemini-3.1-flash-live-preview` |
| `GEMINI_VOICE` | Voice selection | `Kore` |
| `TIMEZONE` | IANA timezone | `America/Los_Angeles` |
| `ESCALATION_PHONE` | Human transfer number | (optional) |

`STREAM_URL` is the WebSocket URL the platform is told to dial. Deployed, it is derived from `FUNCTION_NAME` and `API_URL` and needs no setting. Locally neither is set, so export `STREAM_URL` with the tunnel URL `sinch functions dev` prints — without it `call.incoming` fails with "Cannot determine stream URL".

### Voices

30 voices available. Good fits for a professional agent: **Kore** (firm), **Charon** (informative), **Sulafat** (warm), **Achird** (friendly), **Schedar** (even). Preview all at [aistudio.google.com/apps/bundled/voice-library](https://aistudio.google.com/apps/bundled/voice-library).

## Available tools

The agent can: check availability, book tables, take orders, look up/cancel reservations, check hours and menu, save caller preferences, escalate to a human, and hang up.

Edit `function.ts` to add, remove, or modify tools.

## Customization

- **`assets/customer-prompt.md`**: Agent personality and behavior rules
- **`assets/knowledge.md`**: Business facts (hours, menu, location, policies)
- **`function.ts`**: Tool handlers and business logic
