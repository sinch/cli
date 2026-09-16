# Inbound Call Bridge

Answer an inbound call, greet the caller, and bridge them to an agent — with a second number
to try when the agent never picks up. Ports two developers.sinch.com Voice API v2 tutorials,
[Handle Inbound PSTN Calls](https://developers.sinch.com/docs/voice-2.0/tutorials/inbound-pstn)
and [Call Forwarding](https://developers.sinch.com/docs/voice-2.0/tutorials/call-forwarding),
into one Sinch Function.

## The flow, in words

```
call.incoming
  -> answer
  -> say GREETING_TEXT
  -> caller joins bridge "agent"          (bridgeCall creates it on first reference)
  -> dial AGENT_NUMBER
       onAnswer  -> agent leg joins bridge "agent"  -> caller and agent are connected
       onBusy    -> \
       onReject   -> } dial FALLBACK_NUMBER (same bridge, same four outcomes)
       onTimeout  -> |     onAnswer  -> fallback leg joins bridge "agent"
       onFailure -> /      onBusy / onReject / onTimeout / onFailure -> say NO_ANSWER_TEXT, hangup
```

If `FALLBACK_NUMBER` isn't set, the agent's four failure outcomes go straight to
`NO_ANSWER_TEXT` + hangup — there's nothing to fall back to.

`call.hangup` and `call.failed` are logged through the `completed` handler. Anything else
(an event this template doesn't name) lands in `fallback`, which logs it as unknown.

## Why every outcome is named

A Voice v2 `dial`'s `events` block is all-or-nothing: naming even one outcome (`onAnswer`,
say) detaches the platform's service webhook from **all six** — busy, rejected, timed out,
failed, hung up, and answered. Leave one out and that outcome doesn't fall through to some
default handler; it falls through to nothing; the leg is answered (or fails) into silence.
That's why both the `AGENT_NUMBER` dial and the `FALLBACK_NUMBER` dial spell out `onAnswer`,
`onBusy`, `onReject`, `onTimeout`, and `onFailure` explicitly, even though the four failure
outcomes share one function (`giveUp`, or the fallback dial itself).

## Pointing a Voice v2 service at this function

An inbound call reaches the function through a **Voice v2 service**, not a voice application.
Because `template.json` declares `VOICE_SERVICE_ID`, `sinch functions init inbound-call-bridge`
runs a service picker and writes the id you choose into `.env`:

```bash
sinch functions init inbound-call-bridge --non-interactive --voice-service-id <id>
```

`sinch functions deploy` then points that service's inbound webhook at the deployed function —
every `call.*` event for the service posts to the function root, so `voiceWebhook` is the only
handler the platform needs. `sinch functions dev` repoints the service webhook at the local
tunnel while it's running.

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `AGENT_NUMBER` | Agent phone number to bridge inbound calls to, E.164 | — (required) |
| `FALLBACK_NUMBER` | Second number to try when the agent never answers, E.164 | — (optional) |
| `RING_TIMEOUT` | Seconds to ring the agent, and separately the fallback, before giving up | `20` |
| `GREETING_TEXT` | Text played to the caller right after answer | "Thanks for calling..." |
| `NO_ANSWER_TEXT` | Text played when neither the agent nor the fallback answers | "Sorry, nobody is available..." |
| `VOICE_SERVICE_ID` | Voice API v2 service that routes calls to this function | — |

## Transferring a live call

`POST /transfer` with `{ "callId": "...", "to": "+1..." }` moves a call already in progress to
a different number, using the runtime's `client.transfer` helper (`context.voice.transfer`). It
dials `to` into the call's existing `agent` bridge without disturbing whoever else is on it, and
ends the new leg itself if it never connects — a busy or unanswered transfer target doesn't
strand the original caller on a live, billed call listening to nothing.

This endpoint is optional and Node-only: the C# runtime has no equivalent transfer helper yet,
so the C# version of this template answers `call.incoming` the same way but does not expose
`/transfer`.

## Key patterns

**One bridge name, reused.** Both the agent dial and the fallback dial join `bridgeCall("agent")`
on answer — the same bridge the caller joined right after being answered. Whichever leg
connects first ends up talking to the caller; the other dial is never placed.

**SVAML has no references.** The fallback's four failure outcomes (`say` + `hangup`) are
declared once as a small closure (`giveUp`) and reused across both dials in this function's
TypeScript, but on the wire they're two separate command lists — the platform has no way to
point one `events` block at another.

**Caller id from the called number.** Both dials pass `from: event.call.to.phone.number` — the
Sinch number the caller actually dialed — as the caller id presented to the agent and the
fallback, the same pattern the inbound-PSTN tutorial uses.

## Resources

- [Sinch Functions documentation](https://developers.sinch.com/docs/functions)
- [Handle Inbound PSTN Calls tutorial](https://developers.sinch.com/docs/voice-2.0/tutorials/inbound-pstn)
- [Call Forwarding tutorial](https://developers.sinch.com/docs/voice-2.0/tutorials/call-forwarding)
- [Sinch Voice API Reference](https://developers.sinch.com/docs/voice-2.0/api-reference/voice)
