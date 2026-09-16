# Voice Relay Echo

The no-key way to hear Sinch **Voice Relay** work. Call your voice service, say anything, and
hear it echoed straight back — no LLM, no external API keys, nothing to sign up for beyond a
Sinch voice service. A live dashboard shows the transcript as it happens.

## How it works

```
call.incoming ──▶ / ──▶ answer, bridgeCall("main"),
                         dial VOICE_RELAY leg into the same bridge
                                   │
Phone Call ◀── bridge "main" ──▶ /relay ──▶ echo back "<ECHO_PREFIX> <what you said>"
              (Sinch STT/TTS)     text in/out
```

1. `call.incoming` reaches the function root. It answers the caller, joins them to a bridge
   named `main`, and dials this function's own `/relay` WebSocket as a `VOICE_RELAY` leg into
   the same bridge — identical wiring to the `voice-relay-agent` template. The call-level
   `onHangup` hangs up the relay leg when the caller does.
2. Sinch opens the `/relay` WebSocket and sends `connect`. The function replies `{"command":
   "answer"}`, then speaks `GREETING`.
3. Each time Sinch transcribes a caller turn it sends `text`/`prompt`. The function replies
   immediately with `"<ECHO_PREFIX> <what you said>"` — no network call, no LLM.
4. `interrupt` (barge-in), `dtmf`, and `textPlaybackStart/Stop/Cancel` are logged only.
5. Every line (what the caller said, and the echoed reply) is appended to an in-memory
   transcript for that call, capped at the last 50 lines per call and the last 20 calls
   tracked at once — this is a demo, not a store.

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
      "callId": "call-1234",
      "avgLatencyMs": 3,
      "lines": [
        { "timestamp": "...", "direction": "caller", "text": "hello there" },
        { "timestamp": "...", "direction": "function", "text": "You said: hello there", "latencyMs": 3 }
      ]
    }
  ]
}
```

`latencyMs` on a `function`-direction line is the time from the caller's `text`/`prompt` message
arriving on the relay socket to this function sending its echoed reply — a plain `Date.now()`
diff, nothing fancy. The relay protocol carries no timestamp of its own on `text`/`prompt`
messages, so there is no second "wire latency" number to report; only the reply time above is
tracked. `avgLatencyMs` is the average of that per call.

The dashboard at `GET /` polls `/transcript` every 2 seconds and shows one card per call, with
the average latency in the card header and a Latency column per line. The runtime serves
`public/index.html` at `/` only while `LANDING_PAGE_ENABLED` is `false`, which is this template's
default — set it to `true` and the built-in Sinch landing page takes over `/` instead.

## Setup

1. Run `sinch functions init voice-relay-echo --name my-echo`
2. Set `COMPANY_NAME`, `GREETING`, and `ECHO_PREFIX` when prompted, or keep the defaults
3. Set `VOICE_SERVICE_ID` to the Voice v2 service whose webhook points at this function
4. Run `npm run dev` to start locally

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `LANDING_PAGE_ENABLED` | Show the Sinch landing page at `/` instead of the dashboard | `false` |
| `COMPANY_NAME` | Used in the default greeting | `Your Company` |
| `TTS_VOICE` | Sinch text-to-speech voice | `Emma` |
| `STT_LANGUAGE` | BCP-47 transcription language | `en-US` |
| `GREETING` | Spoken when the relay leg connects | `Hello! Thanks for calling.` |
| `ECHO_PREFIX` | Text spoken before each echoed line | `You said:` |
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
