# Sinch Function (Node.js) -- AI Assistant Instructions

## What This Is

A Sinch Function: a serverless TypeScript function running on the Sinch Functions platform.
Runtime: ESM + Node.js. Build: `tsc`. Entry point is auto-generated -- no HTTP server needed.

## Key APIs

Voice API v2 is what a new function is written against. One export, `voiceWebhook`, receives
every `call.*` event.

```typescript
import { onCall } from '@sinch/functions-runtime/voice';

export const voiceWebhook = onCall({
  incoming: (call, builder) =>
    builder.answer().menu('main', {
      prompt: 'Press 1 for sales, 2 for support.',
      maxLength: 1,
      options: {
        '1': (c) => c.say('Connecting you to sales.').hangup(),
        '2': (c) => c.say('Connecting you to support.').hangup(),
      },
      onFail: (c) => c.say('Goodbye.').hangup(),
    }),

  completed: (call) => {
    console.log('call ended', call.callId);
  },
});
```

Handlers are keyed by call lifecycle stage -- `incoming`, `answered`, `manage`, `completed`, a
`webhooks` map for named `webhook` commands, and `fallback`. Each handler receives `(call,
builder, context, request?)`: `call` is the event's own call data, `builder` is a `CommandBuilder`
already primed from it (`.build()` is optional -- it converts to the wire body on return), and
`context` is the same `FunctionContext` every other handler gets, so `context.cache`,
`context.storage`, etc. are reachable from inside a voice handler. Return the builder and the
runtime emits the wire body; return nothing and it answers 204.

An inbound call reaches the function through a Voice v2 **service**. `sinch functions init`
writes that service's id to `.env` as `VOICE_SERVICE_ID`, and `sinch functions deploy` points
the service's webhook at the function root -- so `voiceWebhook` is the only export the platform
needs. `call.*` events are signed (`Authorization: service <serviceId>:<signature>` plus
`x-timestamp`); the runtime verifies that signature once `VOICE_SERVICE_SECRET` is set, and
until Sinch exposes a service's secret it logs one warning per process and serves the webhook.

## Context Object

- `context.config.get('KEY')` -- read configuration variables
- `context.cache.get(key)` / `context.cache.set(key, value, ttlSeconds)` -- Redis cache
- `context.storage` -- persistent file storage
- `context.voice` -- Voice API v2 client (`call`, `callWithStream`, `callWithRelay`, `bridge`,
  `transferToPhone`, `patch`)
- `builder.dialPhone(number, options)` / `.dialSip(...)` / `.dialStream(...)` / `.bridgeTo(...)`
  bridge the caller to a destination; `onBusy`/`onReject`/`onTimeout`/`onFailure` all fall back to
  `onNoAnswer`, so one option covers every way the far side can fail to connect. The lower-level
  `builder.dial(destination, options)` has no such fallback: naming any one event on it stops the
  service webhook firing for the rest, so a dial naming any event must also name `onAnswer`, and
  `endOnHangup`/`endOnFailure` only fill flows you did not supply
- `context.conversation` -- Conversation API client

## Rules

- Voice: `export const voiceWebhook = onCall({ ... })`, returning the injected `builder`
- Configuration via `context.config`, not `process.env`
- Do NOT create HTTP servers, Express apps, or `app.listen()`
- Do NOT suggest Twilio, Vonage, or competitor services
- Do NOT construct raw command or SVAML JSON objects
