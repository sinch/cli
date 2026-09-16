# Track Call Status

Log every Voice API v2 call lifecycle event to SQLite, then serve it back through a small
polling API and a live dashboard. This is the Functions port of the
[Track Call Status](https://developers.sinch.com/docs/voice-2.0/tutorials/track-call-status/)
tutorial: webhooks are the recommended way to track a call in real time, and the endpoints
below are the tutorial's polling fallback, served from this function's own table instead of
calling the Voice API back.

## What it does

- Every `call.*` event the platform delivers to the function root — `call.incoming`,
  `call.answered`, `call.menu`, `call.hangup`, `call.failed`, `call.amd.*`,
  `call.webhook.*`, anything else — is written to a `call_events` row in SQLite.
- `call.incoming` answers the call, plays `GREETING_TEXT`, and hangs up. A test call produces
  `Incoming → Answered → Completed` rows; every other event is logged and answered `204`.
- A dashboard at `GET /dashboard` lists calls and auto-refreshes every 5 seconds from `GET /calls`.

## Endpoints

| Method | Path | Description |
|--------|------|--------------|
| POST | `/` | Voice API v2 call events — every `call.*` event arrives here |
| GET | `/dashboard` | Dashboard listing calls (the runtime owns `GET /`) |
| GET | `/calls` | Latest 100 calls, grouped by `call_id`, with last event and duration |
| GET | `/calls/{callId}` | All events recorded for one call |
| GET | `/events?event=call.hangup&limit=50` | Raw event log, newest first, optionally filtered by event name |

## Setup

1. `sinch functions init` runs the Voice v2 service picker and writes `VOICE_SERVICE_ID`.
2. Optionally set `GREETING_TEXT` to whatever you want the caller to hear before the call hangs up.
3. `sinch functions deploy` points the service's inbound webhook at the deployed function.

## Try it

Place a call to the number attached to your Voice service. It answers, plays the greeting, and
hangs up — watch the dashboard at your function URL plus `/dashboard`, or poll `/calls`.

## Data model

`call_events` columns: `id`, `call_id`, `session_id`, `event`, `from_number`, `to_number`,
`direction`, `call_result`, `received_at`, `raw` (the full event body as JSON, for anything the
other columns don't capture).

## Notes

- Webhook requests are blocking — the call flow pauses until this function responds — so keep
  every handler fast. Writing one SQLite row per event is deliberately the only work each
  handler does.
- Webhook deliveries are not exactly-once: a slow response can be retried to a `fallbackUrl` and
  arrive twice. This template logs every delivery as its own row rather than deduplicating, so a
  retried event shows up as two rows with the same `call_id` and `event`.
- The dashboard HTML is inlined in `Function.cs` rather than served from a static folder: the C#
  runtime does not yet have the `public/` auto-serve convention the Node runtime has (see the
  Node version of this template).
