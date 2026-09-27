# Number Masking (C#)

Two parties call the same Sinch number and reach each other. Neither sees the other's real number.

A session maps each party's number to the number it should be connected to. Sessions live in `Context.Cache` with a TTL. REST endpoints create, read and delete them; the `call.incoming` handler looks one up and bridges the call.

This template is written against **Voice API v2**. Sinch delivers `call.*` events to `POST /`, and `SinchVoiceController` routes them to `OnIncomingAsync`/`OnCompleted`.

## Endpoints

The REST endpoints carry `[Authorize]`, so callers authenticate over HTTP Basic Auth with either the project's access key pair (`PROJECT_ID_API_KEY` / `PROJECT_ID_API_SECRET`) or an `ADMIN_USER` / `ADMIN_PASSWORD` pair set for this function. The runtime fails closed: with neither pair configured, every `[Authorize]` request is rejected, deployed or local. The voice webhook is not protected that way; Sinch signs it with the voice service secret and the runtime verifies the signature itself.

### POST /v1/mask

Create a session.

```json
{
  "numberA": "+15551234567",
  "numberB": "+15559876543",
  "sinchNumber": "+15558881234",
  "sessionDurationMinutes": 60,
  "metadata": { "orderId": "A-1024" }
}
```

`numberA` and `numberB` are required; a blank `numberA`/`numberB` returns `400` with `{"error": "numberA and numberB are required"}`, no `sinchNumber` and no `SINCH_NUMBER` returns `400` with `{"error": "sinchNumber is required when SINCH_NUMBER is not set"}`. `sinchNumber` defaults to the function's `SINCH_NUMBER`, which the dashboard sets on deploy; pass it only to use another number bound to the same voice service. `sessionDurationMinutes` is optional and defaults to 15. It is capped at `MAX_SESSION_DURATION_MINUTES`, which defaults to 1440 minutes (24 hours). A value of zero or less returns `400` with `{"error": "sessionDurationMinutes must be greater than zero"}`.

Response, `201`:

```json
{
  "sessionIds": [
    "1555123456715558881234",
    "1555987654315558881234"
  ],
  "expiresAt": "2026-09-03T18:30:00.1234567Z",
  "status": "active"
}
```

There is no single session id. Each party gets one, built by concatenating that party's number with `sinchNumber`, both stripped of `+`. The first id belongs to `numberA`, the second to `numberB`.

### GET /v1/mask/{sessionId}

Return the stored session.

```json
{
  "connectTo": "+15559876543",
  "createdAt": "2026-09-03T14:30:00Z",
  "expiresAt": "2026-09-03T15:30:00Z",
  "metadata": { "orderId": "A-1024" }
}
```

`connectTo` is the far end, so the two ids of a pair return mirror images of each other. A missing session returns `404` with `{"error": "Session not found"}`. An expired one is deleted and returns `404` with `{"error": "Session expired"}`.

### DELETE /v1/mask/{sessionId}

Delete one session id. Returns `204` with no body, or `400` if the id is empty. Deleting one id leaves the other half of the pair in place, so delete both to tear a session down early.

### Voice webhook

`POST /` takes every `call.*` event. Two are handled:

- `call.incoming` looks the session up and answers with the commands that bridge the call. With no session, or an expired one, it answers, says the session has expired and hangs up.
- `call.hangup` and `call.failed` log the call id. Sessions expire on their TTL, so there is nothing to clean up.

Anything else answers `204`.

The session id is built from `call.from` and `call.to` the same way `POST /v1/mask` builds it, stripping `+` from both. E.164 and bare-digit forms of the same number therefore resolve to the same session. Both are endpoint objects rather than bare strings, so the number is read from `phone.number`.

`builder.Answer().DialPhone(session.ConnectTo, ...)` answers with:

```json
{
  "commands": [
    { "command": "answer" },
    { "command": "bridgeCall", "bridgeName": "bridge" },
    {
      "command": "dial",
      "callName": "destination",
      "from": { "type": "PHONE", "phone": { "number": "+15558881234" } },
      "to": { "type": "PHONE", "phone": { "number": "+15559876543" } },
      "maxCallDurationSeconds": 3600,
      "events": {
        "onAnswer": [{ "command": "bridgeCall", "bridgeName": "bridge" }],
        "onBusy": [{ "command": "hangup", "callName": "caller" }],
        "onReject": [{ "command": "hangup", "callName": "caller" }],
        "onTimeout": [{ "command": "hangup", "callName": "caller" }],
        "onHangup": [{ "command": "hangup", "callName": "caller" }],
        "onFailure": [{ "command": "hangup", "callName": "caller" }]
      }
    }
  ],
  "callName": "caller",
  "events": {
    "onHangup": [{ "command": "hangup", "callName": "destination" }]
  }
}
```

The inbound leg is named `caller` and joins the bridge immediately; the dialled leg is named `destination` and joins the same bridge once it answers. `DialPhone` sets the dial's `EndOnHangup`/`EndOnFailure` to `caller`, so the caller is never left on a bridge with nothing on the other side — whether the far party hangs up or never picks up at all. That is why all six outcomes appear in the emitted body: naming any one of them detaches the service webhook from all of them, so the builder fills the rest in rather than leaving them handled by nothing.

Teardown runs both ways. The dial's events cover the destination dropping; the call-level `events.onHangup`, which `DialPhone` sets on the returned flow, covers the caller dropping first and hangs the destination up with it. Leave it out and a caller who hangs up first strands the far party on a live, billed leg until `maxCallDurationSeconds`.

`from` is the number the caller dialled — `DialPhone` defaults it to the dialled Sinch number for a phone destination, which is what makes this masking: the far party sees the Sinch number, not the caller.

## Configuration

| Variable | Default | Description |
| --- | --- | --- |
| `MAX_SESSION_DURATION_MINUTES` | `1440` | Maximum allowed session duration in minutes |
| `VOICE_SERVICE_ID` | — | Voice API v2 service that delivers `call.*` webhooks to this function |
| `ADMIN_USER` / `ADMIN_PASSWORD` | — | Basic Auth pair accepted by `[Authorize]`, alongside the project's own access key pair |

`VERBOSE=true` turns on per-call routing logs. `Function.cs` reads it directly; it is not declared in `template.json`.

The masking number defaults to `SINCH_NUMBER`, set on deploy from the number your voice service is
bound to. Pass `sinchNumber` in the `POST /v1/mask` body to use another. On an inbound call, the dialled number
(`call.to`) already tells `OnIncomingAsync` which Sinch number was used, so no configuration is
needed there.

## Usage

1. Create a session for the two numbers. The Sinch number defaults to `SINCH_NUMBER`.
2. Give both parties that Sinch number.
3. Either party dials it and `call.incoming` bridges the call to the other party, showing the Sinch number as caller ID.
4. Delete both session ids when the pairing is over, or let the TTL expire them.

## Call flow

```mermaid
sequenceDiagram
    participant A as Party A
    participant VN as Sinch number
    participant FN as call.incoming handler
    participant B as Party B

    A->>VN: 1. Calls the Sinch number
    VN->>FN: 2. call.incoming
    FN->>FN: 3. Look up from + to
    FN->>VN: 4. answer, bridgeCall, dial connectTo
    VN->>B: 5. Dialled from the Sinch number
    B->>A: 6. Both legs on the bridge

    Note over A,B: Both ends see the Sinch number
```

## Local testing

Set local admin credentials, since the `[Authorize]` endpoints reject every request without a
configured credential pair:

```bash
dotnet user-secrets set "ADMIN_USER" "admin"
dotnet user-secrets set "ADMIN_PASSWORD" "local-dev-password"
```

Run the function:

```bash
dotnet run --urls http://localhost:3000
```

Create a session:

```bash
curl -X POST http://localhost:3000/v1/mask \
  -u admin:local-dev-password \
  -H "Content-Type: application/json" \
  -d '{"numberA": "15551111111", "numberB": "15552222222", "sinchNumber": "15558881234"}'
```

Fire a `call.incoming` for party A:

```bash
curl -X POST http://localhost:3000/ \
  -H "Content-Type: application/json" \
  -d '{
    "event": "call.incoming",
    "call": {
      "callId": "test-123",
      "from": {"phone": {"number": "15551111111"}},
      "to": {"phone": {"number": "15558881234"}}
    }
  }'
```

`test.http` holds the full set of requests, using the same `ADMIN_USER`/`ADMIN_PASSWORD` pair set above.

## Deployment

Point the Voice v2 service's webhook at the deployed function URL and set `VOICE_SERVICE_ID`. One URL covers every `call.*` event.

## Voice v1 (legacy)

The previous version of this template answered the v1 `ice`, `ace`, `pie` and `dice` callbacks and connected the call with `IceSvamletBuilder().Action.ConnectPstn(...)`. Those callbacks still work — `SinchVoiceController` keeps routing them, and deployed functions written against them are unaffected — but new work should not start there. The v1 path authenticates with `VOICE_APPLICATION_KEY` and `VOICE_APPLICATION_SECRET`; v2 uses the project access key pair plus `VOICE_SERVICE_ID`.
