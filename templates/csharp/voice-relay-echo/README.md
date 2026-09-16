# Voice Relay Echo

The no-key way to hear Sinch **Voice Relay** work. Call your voice service, say anything, and
hear it echoed straight back — no LLM, no external API keys, nothing to sign up for beyond a
Sinch voice service. A live dashboard shows the transcript as it happens.

## How it works

```
call.incoming ──▶ / ──▶ Answer, BridgeCall("main"),
                         Dial VOICE_RELAY leg into the same bridge
                                   │
Phone Call ◀── bridge "main" ──▶ /relay ──▶ echo back "<ECHO_PREFIX> <what you said>"
              (Sinch STT/TTS)     text in/out
```

1. `call.incoming` reaches `FunctionController.Handlers.Incoming`. It answers the caller, joins
   them to a bridge named `main`, and dials this function's own `/relay` WebSocket as a
   `VOICE_RELAY` leg into the same bridge — identical wiring to the `voice-relay-agent`
   template. The plan's `OnHangup` hangs up the relay leg when the caller does.
2. Sinch opens the `/relay` WebSocket and sends `connect`. `RelayHandler` replies
   `{"command":"answer"}`, then speaks `GREETING`.
3. Each time Sinch transcribes a caller turn it sends `text`/`prompt`. `RelayHandler` replies
   immediately with `"<ECHO_PREFIX> <what you said>"` — no network call, no LLM.
4. `interrupt` (barge-in), `dtmf`, and `textPlaybackStart/Stop/Cancel` are logged only.
5. Every line is appended to `TranscriptStore`, an in-memory transcript capped at the last 50
   lines per call and the last 20 calls tracked at once — this is a demo, not a store.

### No WebSocket helper yet

`Sinch.Functions.Runtime` calls `UseWebSockets()` in `SinchFunction.cs` but has no controller-level
helper for a WebSocket endpoint the way the Node runtime has `runtime.onWebSocket(...)`. `Init.cs`
maps `/relay` by hand with `SinchWebApplication.Use(...)` middleware, copied from
`voice-relay-agent` verbatim, accepting the upgrade and handing the socket to
`RelayHandler.HandleAsync`.

### Wire protocol caveat

The `/relay` message protocol (`connect`/`answer`/`text`/`prompt`/`interrupt`/`dtmf`/
`textPlaybackStart|Stop|Cancel`, `isLast`, `isInterruptible`) is **not part of the Voice v2
OpenAPI/SVAML contract**. Only the `VOICE_RELAY` destination shape used to dial it (`endpoint`,
`ttsVoice`, `sttLanguage`, `enableInterruptions`, `callHeaders`) is documented in the spec. If a
message name or field ever drifts from what's implemented here, the symptom is a silent or
one-sided call — check the current Voice Relay product documentation first.

## Transcript and latency

`GET /transcript` returns the in-memory transcript grouped by call, newest call first:

```json
{
  "calls": [
    {
      "callId": "call-1730000000000",
      "avgLatencyMs": 2,
      "lines": [
        { "timestamp": "...", "direction": "caller", "text": "hello there", "latencyMs": null },
        { "timestamp": "...", "direction": "function", "text": "You said: hello there", "latencyMs": 2 }
      ]
    }
  ]
}
```

`latencyMs` on a `function`-direction line is the time from the caller's `text`/`prompt` message
arriving on the relay socket to this function sending its echoed reply — a plain
`DateTime.UtcNow` diff, nothing fancy. The relay protocol carries no timestamp of its own on
`text`/`prompt` messages, so there is no second "wire latency" number to report; only the reply
time above is tracked. `avgLatencyMs` is the average of that per call.

`GET /dashboard` polls `/transcript` every 2 seconds and shows one card per call, with the
average latency in the card header and a Latency column per line. Field values are escaped
before being written into the page, the same pattern `track-call-status`'s dashboard uses.

## Setup

1. Run `sinch functions init voice-relay-echo --name my-echo`
2. Set `COMPANY_NAME`, `GREETING`, and `ECHO_PREFIX` when prompted, or keep the defaults
3. Set `VOICE_SERVICE_ID` to the Voice v2 service whose webhook points at this function
4. Run `sinch functions dev` to start locally

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `COMPANY_NAME` | Used in the default greeting | `Your Company` |
| `TTS_VOICE` | Sinch text-to-speech voice | `Emma` |
| `STT_LANGUAGE` | BCP-47 transcription language | `en-US` |
| `GREETING` | Spoken when the relay leg connects | `Hello! Thanks for calling.` |
| `ECHO_PREFIX` | Text spoken before each echoed line | `You said:` |
| `VOICE_SERVICE_ID` | Voice v2 service posting `call.*` events here | (required) |

No secrets — this template calls no external service.

`RELAY_URL` overrides the `wss://` address the relay leg is dialled at. It is derived from
`FUNCTION_URL`/`PUBLIC_URL` when unset, so a deployed function needs nothing; set it to a tunnel
URL for local development, and unset it again before deploying — the platform cannot reach a
laptop.

## What is not covered

- No conversation persistence across restarts — the transcript is in-memory only.
- No content moderation — there's nothing to moderate, this template only echoes.
- No token-by-token streaming — each reply is a single `text` message.
