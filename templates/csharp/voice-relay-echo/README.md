# Voice Relay Echo

The no-key way to hear Sinch **Voice Relay** work. Call your voice service, say anything, and
hear it echoed straight back. No LLM, no external API keys, nothing to sign up for beyond a
Sinch voice service. A live dashboard shows the transcript as it happens.

## How it works

```
call.incoming ──▶ / ──▶ Answer().DialRelay(relay)
                                   │
Phone Call ◀── Voice Relay (Sinch STT/TTS) ──▶ RelayHandler.OnSpeechAsync
                                                echoes back "<ECHO_PREFIX> <what you said>"
```

1. `FunctionInit.ConfigureServices` registers `RelayHandler` with `AddVoiceRelay<RelayHandler>()`,
   which maps the relay socket itself and carries the voice, language and greeting defaults — no
   endpoint, bridge, or leg to wire up by hand.
2. `call.incoming` reaches `FunctionController.OnIncoming`, which answers the caller and dials the
   registered relay handler with `builder.Answer().DialRelay(relay)`. `DialRelay` bridges the
   caller to the relay leg and tears both down together, the same live-leg rule every `Dial*`
   helper follows.
3. Once the socket answers and `GREETING` has played, `RelayHandler.OnConnectedAsync` fires and
   records the greeting to the transcript.
4. Each time Sinch transcribes a caller turn, `RelayHandler.OnSpeechAsync` fires with the text.
   It replies immediately via `Call.SendAsync("<ECHO_PREFIX> <what you said>")` — no network call,
   no LLM.
5. `OnDigits` (DTMF) and `OnInterrupted` (barge-in) are logged only; `OnEndedAsync` logs when the
   socket closes.
6. Every line is appended to `TranscriptStore`, an in-memory transcript capped at the last 50
   lines per call and the last 20 calls tracked at once — this is a demo, not a store. It's
   registered as a singleton and injected into both `RelayHandler` and `FunctionController`.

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
| `TTS_VOICE` | Sinch text-to-speech voice | platform default |
| `STT_LANGUAGE` | BCP-47 transcription language | platform default |
| `GREETING` | Spoken when the relay leg connects | `Hello! Thanks for calling.` |
| `ECHO_PREFIX` | Text spoken before each echoed line | `You said:` |
| `VOICE_SERVICE_ID` | Voice v2 service posting `call.*` events here | (required) |

No secrets — this template calls no external service.

## What is not covered

- No conversation persistence across restarts — the transcript is in-memory only.
- No content moderation — there's nothing to moderate, this template only echoes.
- No token-by-token streaming — each reply is a single `text` message.
