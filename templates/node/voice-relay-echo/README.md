# Voice Relay Echo

The no-key way to hear Sinch **Voice Relay** work. Call your voice service, say anything, and
hear it echoed straight back. No LLM, no external API keys, nothing to sign up for beyond a
Sinch voice service. A live dashboard shows the transcript as it happens.

## How it works

```
call.incoming ──▶ answer, dialRelay(relay)
                                   │
Phone Call ◀── voiceRelay's /relay socket ──▶ "You said: <what you said>"
              (Sinch STT/TTS)     text in/out
```

1. `call.incoming` reaches the function root. It answers the caller and dials `relay` — a
   `voiceRelay` handle (from `@sinch/functions-runtime/voice`) — which owns the bridge, the
   `VOICE_RELAY` leg, and ending the caller when the relay leg goes away — identical wiring to
   the `voice-relay-agent` template.
2. `voiceRelay` connects the leg, replies to its `connect` message, and calls `onConnected` with
   a `RelayCall`. The handler speaks a greeting.
3. Each time Sinch transcribes a caller turn, `onSpeech` fires with the text. The handler replies
   immediately with `call.send("You said: " + text)` — no network call, no LLM.
4. Every line (what the caller said, and the echoed reply) is appended to an in-memory
   transcript for that call, capped at the last 20 calls tracked at once — this is a demo, not a
   store.

### Wire protocol caveat

Under `voiceRelay`, this function never sees the `/relay` wire protocol
(`connect`/`answer`/`text`/`prompt`/`interrupt`/`dtmf`/`textPlaybackStart|Stop|Cancel`) directly —
`voiceRelay` owns the socket, the handshake, and the JSON framing, and exposes
`onSpeech`/`onDigits`/`onInterrupted`/`onEnded`/`send` instead. That protocol is still not part of
the Voice v2 OpenAPI/SVAML contract — only the `VOICE_RELAY` destination shape used to dial it
(`endpoint`, `ttsVoice`, `sttLanguage`, `enableInterruptions`, `callHeaders`) is — so a
platform-side change to it is a runtime concern, not a template one.

## Transcript

`GET /transcript` returns the in-memory transcript grouped by call, newest call first:

```json
{
  "calls": [
    {
      "callId": "call-1234",
      "lines": [
        { "timestamp": "...", "direction": "caller", "text": "hello there" },
        { "timestamp": "...", "direction": "function", "text": "You said: hello there" }
      ]
    }
  ]
}
```

The dashboard at `GET /` polls `/transcript` every 2 seconds and shows one card per call.

## Setup

1. Run `sinch functions init voice-relay-echo --name my-echo`
2. Set `VOICE_SERVICE_ID` to the Voice v2 service whose webhook points at this function
3. Run `npm run dev` to start locally

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `VOICE_SERVICE_ID` | Voice v2 service posting `call.*` events here | (required) |

No secrets — this template calls no external service.

`RELAY_URL` overrides the `wss://` address the relay leg is dialled at. It is derived from
`FUNCTION_NAME` and `API_URL` when unset, so a deployed function needs nothing; set it to a
tunnel URL for local development, and unset it again before deploying — the platform cannot
reach a laptop.

## What is not covered

- No conversation persistence across restarts — the transcript is in-memory only.
- No content moderation — there's nothing to moderate, this template only echoes.
- No token-by-token streaming — each reply is a single `text` message.
