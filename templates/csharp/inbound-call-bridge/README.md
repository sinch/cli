# Inbound Call Bridge (C#)

Answer an inbound call, greet the caller, and bridge them to an agent, with a second number
to try when the agent never picks up. Ports two developers.sinch.com Voice API v2 tutorials,
[Handle Inbound PSTN Calls](https://developers.sinch.com/docs/voice-2.0/tutorials/inbound-pstn)
and [Call Forwarding](https://developers.sinch.com/docs/voice-2.0/tutorials/call-forwarding),
into one Sinch Function.

## The flow, in words

```
call.incoming
  -> Answer
  -> Say GREETING_TEXT
  -> DialPhone AGENT_NUMBER (leg "agent")
       answered      -> caller and agent are bridged
       never answers -> DialPhone FALLBACK_NUMBER (leg "fallback")
                           answered      -> caller and fallback are bridged
                           never answers -> Say NO_ANSWER_TEXT, Hangup
```

If `FALLBACK_NUMBER` isn't set, the agent leg never answering goes straight to
`NO_ANSWER_TEXT` + hangup — there's nothing to fall back to.

`call.hangup` and `call.failed` are logged through `OnCompleted`. Anything else (an event this
template doesn't claim) isn't overridden, so it answers 204.

## Why one `OnNoAnswer` covers four outcomes

Busy, rejected, timed out, and failed to set up are four different platform outcomes, but this
template treats them identically: whichever one fires, try the fallback (or give up). `DialPhone`'s
`BridgeToOptions.OnNoAnswer` covers all four in one place — set `OnBusy`/`OnReject`/`OnTimeout`/
`OnFailure` individually instead if a future version of this template needs to react to them
differently.

## Pointing a Voice v2 service at this function

An inbound call reaches the function through a **Voice v2 service**, not a voice application.
Because `template.json` declares `VOICE_SERVICE_ID`, `sinch functions init inbound-call-bridge`
runs a service picker and writes the id you choose into `appsettings.json`:

```bash
sinch functions init inbound-call-bridge --non-interactive --voice-service-id <id>
```

`sinch functions deploy` then points that service's inbound webhook at the deployed function —
every `call.*` event for the service posts to the function root, and `SinchVoiceController`
dispatches it to `OnIncoming`/`OnCompleted` by event name. `sinch functions dev` repoints the
service webhook at the local tunnel while it's running.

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

`Context.Voice.TransferToPhoneAsync(callId, to)` exists on this runtime for moving a live call
mid-call, but this template stays call-handling only — no custom endpoint is added here. See
`docs/voice-v2.md` in the runtime repo for `TransferTo*`.

## Key patterns

**`DialPhone` bridges for you.** Each dial joins the still-live caller leg to the destination on
answer and tears both legs down together — no manual bridge name or `BridgeCall` needed.

**Caller id from the called number.** `DialPhone` defaults `From` to the Sinch number the caller
actually dialed for a phone destination, the same pattern the inbound-PSTN tutorial uses — this
template doesn't set it explicitly.

## Voice v1 (legacy)

`Context.Voice` is Voice API v2. The previous generation is still reachable as `Context.Voice.V1`,
non-null only when `VOICE_APPLICATION_KEY` and `VOICE_APPLICATION_SECRET` are set. New voice
functions should not start there.

## Resources

- [Sinch Functions documentation](https://developers.sinch.com/docs/functions)
- [Handle Inbound PSTN Calls tutorial](https://developers.sinch.com/docs/voice-2.0/tutorials/inbound-pstn)
- [Call Forwarding tutorial](https://developers.sinch.com/docs/voice-2.0/tutorials/call-forwarding)
- [Sinch Voice API Reference](https://developers.sinch.com/docs/voice-2.0/api-reference/voice)
