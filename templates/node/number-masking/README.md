# Number Masking

Anonymous communication between two parties through a Sinch number.

A session pairs two phone numbers with a Sinch number. While it is active, either party can call
that Sinch number and is connected to the other. Neither party sees the other's real number: both
see the Sinch number as the caller ID.

## How it works

The call side runs on Voice API v2. Every `call.*` event the service in `VOICE_SERVICE_ID` raises is
posted to `POST /` and reaches the one `voiceWebhook` export, which `onCall` routes by event name.

A session is written to `context.cache` twice, once per direction, keyed on `mask:caller:sinchNumber`
(digits only). The value is just the other party's number. Keying on the pair, not the caller alone,
lets one number sit in several sessions at once — one per Sinch number, useful when an app has a pool
of numbers and hands out a different one per session.

`call.incoming` looks up `mask:caller:dialledNumber`. With no session it answers, plays a message and
hangs up; otherwise it dials the other party straight through:

```ts
builder.answer().dialPhone(other, {
  from: sinchNumber,
  timeout: 30,
  maxDuration: 3600,
});
```

`from` is the Sinch number, so the dialled party sees it rather than the caller. `dialPhone` ties both
legs together on its own — whichever side hangs up first ends the call for both, so there is nothing
else to arrange.

## API endpoints

`/mask` and `/deleteMask` are protected by HTTP Basic Auth: `ADMIN_USER` / `ADMIN_PASSWORD`, or the function's own project key pair.
`voiceWebhook` is not, because the Voice Platform signs those events and the runtime verifies the
signature itself.

### POST /mask

Creates a session between two numbers.

```json
{
  "numberA": "+15551234567",
  "numberB": "+15559876543",
  "sinchNumber": "+15558881234"
}
```

`numberA`, `numberB` and `sinchNumber` are all required and `numberA`/`numberB` must differ.
`sinchNumber` is the number your voice service is bound to — the function has no way to look a
service's assigned number up on its own, so pass it explicitly. Sessions last 4 hours. Returns 201
with both numbers, the Sinch number and `expiresAt`, or 400 if a number is missing or the two are
equal.

### DELETE /deleteMask?numberA=...&numberB=...&sinchNumber=...

Deletes both directions of the session. `sinchNumber` must match the value used to create it.
Returns 200, or 400 if a number is missing.

### GET /

Lists active sessions: `{ sessions: [{ caller, sinchNumber, connectsTo }, ...] }`.

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `VOICE_SERVICE_ID` | Voice API v2 service that delivers `call.*` webhooks to this function | — |

There is no `SINCH_NUMBER` setting. The masking number is the number your voice service is bound
to — pass it as `sinchNumber` on `POST /mask` (and matching `DELETE /deleteMask` calls). On an
inbound call, the dialled number (`call.to`) already tells `call.incoming` which Sinch number was
used, so no configuration is needed there.

## Example

```bash
curl -X POST http://localhost:3000/mask \
  -H "Content-Type: application/json" \
  -d '{"numberA":"+15551111111","numberB":"+15552222222","sinchNumber":"+15558881234"}'
```

Both parties then call the Sinch number and reach each other until the session expires.
`sinch functions deploy` points the Voice service's webhook at the deployed function, so `voiceWebhook`
is the only voice export the platform needs.

## Files

- `function.ts`: the `voiceWebhook` export and the two session endpoints
- `template.json`: template metadata
- `test.http`: the session endpoints plus `call.incoming` bodies
