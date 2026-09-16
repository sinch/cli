# Inbound Call Bridge (C#)

Answer an inbound call, greet the caller, and bridge them to an agent — with a second number
to try when the agent never picks up. Ports two developers.sinch.com Voice API v2 tutorials,
[Handle Inbound PSTN Calls](https://developers.sinch.com/docs/voice-2.0/tutorials/inbound-pstn)
and [Call Forwarding](https://developers.sinch.com/docs/voice-2.0/tutorials/call-forwarding),
into one Sinch Function.

## The flow, in words

```
call.incoming
  -> Answer
  -> Say GREETING_TEXT
  -> caller joins bridge "agent"          (BridgeCall creates it on first reference)
  -> Dial AGENT_NUMBER
       OnAnswer  -> agent leg joins bridge "agent"  -> caller and agent are connected
       OnBusy    -> \
       OnReject   -> } Dial FALLBACK_NUMBER (same bridge, same four outcomes)
       OnTimeout  -> |     OnAnswer  -> fallback leg joins bridge "agent"
       OnFailure -> /      OnBusy / OnReject / OnTimeout / OnFailure -> Say NO_ANSWER_TEXT, Hangup
```

If `FALLBACK_NUMBER` isn't set, the agent's four failure outcomes go straight to
`NO_ANSWER_TEXT` + hangup — there's nothing to fall back to.

`call.hangup` and `call.failed` are logged through `Completed`. Anything else (an event this
template doesn't claim) lands in `Fallback`, which logs it as unknown.

## Why every outcome is named

A Voice v2 `Dial`'s events are all-or-nothing: naming even one outcome (`OnAnswer`, say)
detaches the platform's service webhook from **all six** — busy, rejected, timed out, failed,
hung up, and answered. Leave one out and that outcome doesn't fall through to some default
handler; it falls through to nothing. That's why both the `AGENT_NUMBER` dial and the
`FALLBACK_NUMBER` dial spell out `OnAnswer`, `OnBusy`, `OnReject`, `OnTimeout`, and `OnFailure`
explicitly, even though the four failure outcomes share one builder (`NoAnswer(...)`, or the
fallback dial itself).

## Pointing a Voice v2 service at this function

An inbound call reaches the function through a **Voice v2 service**, not a voice application.
Because `template.json` declares `VOICE_SERVICE_ID`, `sinch functions init inbound-call-bridge`
runs a service picker and writes the id you choose into `appsettings.json`:

```bash
sinch functions init inbound-call-bridge --non-interactive --voice-service-id <id>
```

`sinch functions deploy` then points that service's inbound webhook at the deployed function —
every `call.*` event for the service posts to the function root, so `SinchVoiceController`'s
`Handlers` is the only routing the platform needs. `sinch functions dev` repoints the service
webhook at the local tunnel while it's running.

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `AGENT_NUMBER` | Agent phone number to bridge inbound calls to, E.164 | — (required) |
| `FALLBACK_NUMBER` | Second number to try when the agent never answers, E.164 | — (optional) |
| `RING_TIMEOUT` | Seconds to ring the agent, and separately the fallback, before giving up | `20` |
| `GREETING_TEXT` | Text played to the caller right after answer | "Thanks for calling..." |
| `NO_ANSWER_TEXT` | Text played when neither the agent nor the fallback answers | "Sorry, nobody is available..." |
| `VOICE_SERVICE_ID` | Voice API v2 service that routes calls to this function | — |

## No `/transfer` endpoint here

The Node version of this template exposes `POST /transfer` using the Node runtime's
`client.transfer` helper to move a live call to another number mid-call. The C# runtime has no
equivalent helper yet — patching a live call's bridge would need to be hand-built from
`Context.Voice.PatchAsync` and a `Dial` into the existing bridge, the same construction
`buildTransferCommands` does on the Node side — so this template stays call-handling only. Port
the Node `transfer` handler's `context.voice.transfer({ callId }, to, { bridgeName: "agent" })`
call by hand if you need the same behavior here.

## Key patterns

**One bridge name, reused.** Both the agent dial and the fallback dial join `BridgeCall("agent")`
on answer — the same bridge the caller joined right after being answered. Whichever leg
connects first ends up talking to the caller; the other dial is never placed.

**SVAML has no references.** The fallback's four failure outcomes (`Say` + `Hangup`) are
declared once as a small local function (`NoAnswer`) and reused across both dials in this
function's C#, but on the wire they're two separate command lists — the platform has no way to
point one `events` block at another.

**Caller id from the called number.** Both dials pass `From: request.Call.To`'s phone number —
the Sinch number the caller actually dialed — as the caller id presented to the agent and the
fallback, the same pattern the inbound-PSTN tutorial uses.

## Voice v1 (legacy)

`Context.Voice` is Voice API v2. The previous generation is still reachable as `Context.Voice.V1`,
non-null only when `VOICE_APPLICATION_KEY` and `VOICE_APPLICATION_SECRET` are set. New voice
functions should not start there.

## Resources

- [Sinch Functions documentation](https://developers.sinch.com/docs/functions)
- [Handle Inbound PSTN Calls tutorial](https://developers.sinch.com/docs/voice-2.0/tutorials/inbound-pstn)
- [Call Forwarding tutorial](https://developers.sinch.com/docs/voice-2.0/tutorials/call-forwarding)
- [Sinch Voice API Reference](https://developers.sinch.com/docs/voice-2.0/api-reference/voice)
