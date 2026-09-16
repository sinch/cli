# Number Masking

Anonymous communication between two parties through a Sinch number with session management.

A session pairs two phone numbers. While it is active, either party can call the Sinch number and is
connected to the other. Neither party sees the other's real number: both see the Sinch number as the
caller ID.

## How it works

The call side runs on Voice API v2. Every `call.*` event the service in `VOICE_SERVICE_ID` raises is
posted to `POST /` and reaches the one `voiceWebhook` export, which `onCall` routes by event name.

A session is written to `context.cache` twice, once per direction, keyed on `caller:sinchNumber`.
`call.incoming` looks up that key. With no session, or an expired one, it answers, plays a message and
hangs up; otherwise it increments the call count and returns this plan:

```ts
{
  commands: commands()
    .answer()
    .bridgeCall('bridge')
    .dial(session.to, {
      callName: 'destination',
      from: sinchNumber,
      onAnswer: (leg) => leg.bridgeCall('bridge'),
      endOnHangup: 'origin',
      endOnFailure: 'origin',
    })
    .build(),
  callName: 'origin',
  onHangup: commands().hangup('destination').build(),
}
```

The inbound leg answers and joins the bridge, then the other party is dialled into that same bridge on
answer — that is what puts the two legs together. `from` is the Sinch number, so the dialled party sees
it rather than the caller.

`callName: 'origin'` names the inbound leg, and both `endOnHangup` and `endOnFailure` point at it.
Naming any outcome on a `dial` detaches the service webhook from all six of them, so anything this call
relies on has to be named here. Without `endOnFailure`, a busy or unanswered party would end only the
leg that never connected, leaving the caller on a live call listening to an empty bridge.

Those only cover the dialled party dropping. Teardown does not cascade, so the plan's own `onHangup` —
emitted on the wire as `events.onHangup` — covers the other direction and ends `destination` when the
caller hangs up first; without it the dialled party would sit on an answered, billed leg attached to an
empty bridge until the one-hour `maxDuration`.

`call.hangup` and `call.failed` reach `completed`, which logs and returns nothing — the runtime answers
`204`. A plan-level `events` block can detach the service webhook from that leg's `call.hangup`, so the
log may only appear for the dialled leg. Nothing is cleaned up there either way, because the cache TTL
expires the session on its own.

## API endpoints

The three endpoints below are protected by HTTP Basic Auth against your project API key and secret.
`voiceWebhook` is not, because the Voice Platform signs those events and the runtime verifies the
signature itself.

### POST /mask

Creates a session between two numbers.

```json
{
  "numberA": "+15551234567",
  "numberB": "+15559876543",
  "sessionDurationMinutes": 60,
  "metadata": {}
}
```

`numberA` and `numberB` are required and must differ. `sessionDurationMinutes` falls back to
`DEFAULT_SESSION_DURATION_MINUTES` and is capped at `MAX_SESSION_DURATION_MINUTES`. Returns 201 with
both numbers, the Sinch number and `expiresAt`, or 400 if a number is missing or the two are equal.

### GET /getMask?numberA=...&numberB=...

Returns the session status, creation and expiry times, call count and last call time. Returns 400 if a
number is missing and 404 if there is no session, or if it has expired, in which case both directions
are deleted.

### DELETE /deleteMask?numberA=...&numberB=...

Deletes both directions of the session. Returns 200, or 400 if a number is missing.

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `VOICE_SERVICE_ID` | Voice API v2 service that delivers `call.*` webhooks to this function | — |
| `SINCH_NUMBER` | The Sinch number used for masking calls | `+15558881234` |
| `DEFAULT_SESSION_DURATION_MINUTES` | Default session duration in minutes | `240` |
| `MAX_SESSION_DURATION_MINUTES` | Maximum allowed session duration in minutes | `1440` |

## Example

```bash
curl -X POST http://localhost:3000/mask \
  -H "Content-Type: application/json" \
  -d '{"numberA":"+15551111111","numberB":"+15552222222","sessionDurationMinutes":60}'
```

Both parties then call the Sinch number and reach each other until the session expires.
`sinch functions deploy` points the Voice service's webhook at the deployed function, so `voiceWebhook`
is the only voice export the platform needs.

## Files

- `function.ts`: the `voiceWebhook` export and the three session endpoints
- `template.json`: template metadata
- `test.http`: the session endpoints plus `call.incoming` and `call.hangup` bodies
