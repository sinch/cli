# Voice Relay AI Chatbot

Answers inbound calls and lets the caller talk to an LLM in real time, using Sinch **Voice
Relay** instead of raw audio streaming: Sinch does speech-to-text and text-to-speech on its
side, and this function only ever sends and receives plain text.

This is the Sinch Functions port of the developers.sinch.com tutorial ["Connect an AI Chatbot
(Voice Relay)"](https://developer.sinch.com/docs/voice-2.0/tutorials/voice-relay/), which ships
as a standalone Python + LangChain server. This template is the same behavior running as one
Sinch Function, using plain `HttpClient` calls to the provider APIs instead of LangChain.

## How it works

```
call.incoming ──▶ / ──▶ Answer, BridgeCall("main"),
                         Dial VOICE_RELAY leg into the same bridge
                                   │
Phone Call ◀── bridge "main" ──▶ /relay ──▶ LLM_PROVIDER (OpenAI / Anthropic / Gemini)
              (Sinch STT/TTS)     text in/out
```

1. `call.incoming` reaches `FunctionController.Handlers.Incoming`. It answers the caller, joins
   them to a bridge named `main`, and dials this function's own `/relay` WebSocket as a
   `VOICE_RELAY` leg into the same bridge. The plan's `OnHangup` hangs up the relay leg when the
   caller does.
2. Sinch opens the `/relay` WebSocket and sends `connect`. `RelayHandler` replies
   `{"command":"answer"}`, then speaks the `GREETING`.
3. Each time Sinch transcribes a caller turn it sends `text`/`prompt`. The handler appends it to
   an in-memory, per-connection history, calls the configured LLM, and replies
   `{"command":"text","text":...,"isLast":true,"isInterruptible":true}` for Sinch to speak back.
4. `interrupt` (barge-in), `dtmf`, and `textPlaybackStart/Stop/Cancel` are logged. History is
   discarded when the socket closes — there is no persistence across calls.
5. If the LLM call fails, the caller hears a short spoken apology instead of silence.

### No WebSocket helper yet

`Sinch.Functions.Runtime` calls `UseWebSockets()` in `SinchFunction.cs` but has no controller-level
helper for a WebSocket endpoint the way the Node runtime has `runtime.onWebSocket(...)`. `Init.cs`
maps `/relay` by hand with `SinchWebApplication.Use(...)` middleware, accepting the upgrade and
handing the socket to `RelayHandler.HandleAsync`. This is intentionally small and self-contained;
expect the runtime to grow a first-class WebSocket helper, at which point this middleware can be
replaced with it.

### Wire protocol caveat

The `/relay` message protocol (`connect`/`answer`/`text`/`prompt`/`interrupt`/`dtmf`/
`textPlaybackStart|Stop|Cancel`, `isLast`, `isInterruptible`) is **not part of the Voice v2
OpenAPI/SVAML contract**. Only the `VOICE_RELAY` destination shape used to dial it (`endpoint`,
`ttsVoice`, `sttLanguage`, `enableInterruptions`, `callHeaders`) is documented in the spec. If a
message name or field ever drifts from what's implemented here, the symptom is a silent or
one-sided call — check the current Voice Relay product documentation first.

## LLM providers

Set `LLM_PROVIDER` to one of:

| `LLM_PROVIDER` | Default `LLM_MODEL` | Secret used |
|---|---|---|
| `openai` (default) | `gpt-4o-mini` | `LLM_API_KEY` (OpenAI API key) |
| `anthropic` | `claude-haiku-4-5` | `LLM_API_KEY` (Anthropic API key) |
| `gemini` | `gemini-2.0-flash` | `LLM_API_KEY` (Google AI Studio key) |

Each provider is one plain `HttpClient` request against its native REST API — no SDKs. Latency
dominates a phone conversation, so the defaults are fast models rather than flagship ones;
override with `LLM_MODEL` if you need a specific one.

## Setup

1. Run `sinch functions init voice-relay-agent --name my-agent`
2. Set `COMPANY_NAME`, `LLM_PROVIDER` (or keep the OpenAI default), and `LLM_API_KEY` when
   prompted
3. Set `VOICE_SERVICE_ID` to the Voice v2 service whose webhook points at this function
4. Edit `assets/system_prompt.md` to change the receptionist persona
5. Run `sinch functions dev` to start locally

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `COMPANY_NAME` | Used in the greeting and system prompt | `Your Company` |
| `TTS_VOICE` | Sinch text-to-speech voice | `Emma` |
| `STT_LANGUAGE` | BCP-47 transcription language | `en-US` |
| `GREETING` | Spoken when the relay leg connects | `Hello! Thanks for calling.` |
| `LLM_PROVIDER` | `openai`, `anthropic`, or `gemini` | `openai` |
| `LLM_MODEL` | Model ID for the chosen provider | see table above |
| `VOICE_SERVICE_ID` | Voice v2 service posting `call.*` events here | (required) |

`LLM_API_KEY` (secret) — API key for the configured `LLM_PROVIDER`.

`RELAY_URL` overrides the `wss://` address the relay leg is dialled at. It is derived from
`FUNCTION_URL`/`PUBLIC_URL` when unset, so a deployed function needs nothing; set it to a tunnel
URL for local development, and unset it again before deploying — the platform cannot reach a
laptop.

## What is not covered

- No conversation persistence across calls — the tutorial and this port both discard history on
  disconnect. For production, persist by `callId`.
- No content moderation on LLM output before it reaches the caller's ear.
- No token-by-token streaming — each reply is a single `text` message, matching the tutorial's
  "keep it simple with one full reply" note.
