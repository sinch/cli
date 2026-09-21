# Grok Voice Agent (xAI)

Answer calls to your Sinch number with an [xAI Grok](https://x.ai) voice agent, bridged over SIP.

## Why this template

Grok is speech-to-speech. It hears the caller and speaks back directly, so there is no STT, LLM and
TTS chain to wire together or tune for latency.

xAI's Direct SIP accepts calls from any carrier, so the Sinch number you already own becomes the
agent's number. No porting.

Prompt, voice, tools and languages are configured in the xAI console, not in this repo. The function
decides *which* calls reach the agent and what context rides along with them.

The function speaks SIP and never the xAI REST API, so it holds no API key.

## Features

- Inbound PSTN to Sinch to Grok bridge over Voice API v2
- Per-call context passed as custom SIP headers, surfaced to xAI as `sip_headers`
- Per-call cost estimate logged on disconnect
- `/config` behind `[Authorize]`, the voice webhook left to the platform's own signature

## Use cases

- Front-desk reception and after-hours answering
- Tier-1 support triage, with escalation configured as an agent tool
- Order status, booking and FAQ lines
- Multilingual inbound lines, where Grok auto-detects across 20+ languages

## How it works

```
  Caller (PSTN)
       │
       ▼
  Sinch number ──► call.incoming ──► answer
                                     bridgeCall 'bridge'
                                     dial SIP ──► leg 'agent'
                                                     │
                                                     ▼
                              sip:{number}@sip.voice.x.ai:5061;transport=tls
                                                     │
                                                     ▼
                                    on answer: bridgeCall 'bridge'
                                    Grok answers and talks
```

The inbound leg is named `origin` and the agent leg `agent`. Both join a bridge called `bridge`,
which is what carries audio between them. The agent leg's `endOnHangup` and `endOnFailure` both name
`origin`, so Grok hanging up — or never picking up — ends the caller's leg too. Without them the
caller sits on a bridge with nothing on the other side until `XAI_MAX_CALL_DURATION` runs out.

Teardown does not cascade in v2, so the plan names the other direction too: `Plan.OnHangup` hangs up
the `agent` leg when the caller hangs up. Without it the SIP leg to xAI outlives the caller and bills
audio into an empty bridge until `XAI_MAX_CALL_DURATION`. Naming it detaches the service webhook from
that outcome, so a bridged call may end without posting `call.hangup` to the function — the cost log
below is best-effort on live calls.

The dial's `from` is set only when the caller id is a real E.164 phone number. `from` is a union whose
SIP member has a different shape, and both members are `additionalProperties: false`, so a SIP origin
or a withheld `Anonymous` put into the phone member is a body the platform rejects — which fails the
inbound call. The `X-Caller-Number` header carries the raw value either way.

## Voice API v2

This template is a Voice v2 function. Sinch delivers `call.*` events to `POST /` and
`VoiceController.Handlers` answers them with command lists:

| Event | Handler | Behaviour |
|---|---|---|
| `call.incoming` | `BridgeToAgent` | Answers, joins `bridge`, dials Grok into it with three `X-` headers. Answers, says so and hangs up if no agent number can be resolved (see `ResolveAgentNumber`). |
| `call.hangup` / `call.failed` | `LogCallEnded` | Logs duration, result, reason and an estimated Grok cost. Returns 204. Not reached when the bridged plan's `OnHangup` claims the outcome. |
| anything else | — | 204 No Content. |

`VOICE_SERVICE_ID` names the v2 service whose webhook points at this function. It is what tells the
CLI and the platform this function speaks v2.

`Ice()` is still overridden because `SinchVoiceController` declares it abstract. It answers 200 and
nothing else; a v2 service never sends `ice`.

### The `sip:` scheme is required here — the opposite of v1

v1's `connectSip` took a **bare** address, and a `sip:` prefix on it made every call fail instantly
with `CONGESTION`.

v2 is the other way round. `sip.endpoint` carries `pattern: "^sips?:"`, and the platform derives the
transport default from the scheme (`UDP` for `sip:`, `TLS` for `sips:`). So the prefix is required,
and stripping it is the bug. `BuildAgentSipUri()` emits
`sip:{number}@{domain}:{port};transport={transport}` and the dial sets `transport` explicitly on top,
which overrides the scheme default.

The user part of that address is the **Direct SIP phone number you registered with xAI**, not an
agent id. xAI routes the INVITE to whichever agent is attached to that number. That number is
almost always the Sinch number the caller dialled, so `BridgeToAgent` uses it by default;
`XAI_SIP_NUMBER` only needs setting when the registered number differs.

> This is the one place where Grok differs sharply from the `11labs-leadgen` template. ElevenLabs
> puts the *agent id* in the SIP user part. xAI puts the *phone number* there. Do not copy the
> ElevenLabs URI shape.

## Quick start

1. **Create the agent** in the xAI Voice Agent Builder. Give it a prompt, a voice and any tools it
   needs, including a transfer tool if callers should be able to reach a human. See
   [Transfers](#transfers).

2. **Configure and deploy.**

   ```bash
   sinch functions init grok-voice --name my-agent
   cd my-agent
   sinch functions deploy
   ```

   Pick a Voice v2 service when the CLI asks — that fills in `VOICE_SERVICE_ID` and points the
   service webhook at the function. There are no secrets to set, because the function never calls
   the xAI REST API. Note the Sinch number that service owns; that is the number you register with
   xAI next.

3. **Register that Sinch number with xAI as a Direct SIP number, and attach the agent to it.** The
   console works, and so does the API. A BYO-trunk number is registrable either way:

   ```bash
   curl -X POST https://api.x.ai/v2/phone-numbers \
     -H "Authorization: Bearer $XAI_API_KEY" \
     -H "Content-Type: application/json" \
     -d '{
       "origin": "byo_trunk",
       "name": "sinch-inbound",
       "phone_number": "+15551234567",
       "webhook": { "name": "incoming", "url": "https://example.com/xai-webhook" },
       "sip_auth": { "allowed_addresses": ["203.0.113.0/24"] }
     }'
   ```

   The console-only restriction people often quote applies to provisioning xAI's *own* numbers, not
   to registering a number you already own on your own trunk.

   The response includes a `dispatch_signing_secret`, shown **once**. Save it only if you intend to
   receive that webhook. This template does not: with an agent attached to the number, xAI answers on
   its own, and a receiver is needed only if you want to drive the Grok session yourself over
   `wss://api.x.ai/v1/realtime?call_id=...`.

   Then attach the agent from step 1 to the number. `XAI_SIP_NUMBER` never needs setting here: the
   function dials whatever number the caller dialled, which is the Sinch number you just
   registered. Only set `XAI_SIP_NUMBER` if the number you register with xAI is ever different
   from the Sinch number callers actually dial.

4. **Choose a SIP authentication method** on that number:

   - **IP allowlist.** `sip_auth.allowed_addresses`, the CIDR ranges your carrier signals from.
   - **Digest authentication.** A username and password you also configure at the carrier.

   > **TODO:** Sinch's SIP signalling CIDR ranges are not published in this repo. Ask Sinch support
   > for the egress ranges for your region before choosing the IP allowlist, or use digest auth.

5. **Call your Sinch number.** Grok should answer within a second or two.

## CRITICAL: SIP transport and media encryption

- **Signalling defaults to TLS on port 5061.** xAI's documented destination,
  `sip:{number}@sip.voice.x.ai;transport=tls`, carries no port at all. The one place `5060`
  appears in xAI's docs is unrelated: a Telnyx trunk's *inbound* FQDN setting, not the port Sinch
  dials xAI on. 5061/TLS is the pair the node grok-voice template verified on a live call; a live
  registration reporting its own `sipHost` as `8.228.120.166:5060` does not connect.
- **Port and transport change together.** `XAI_SIP_PORT` and `XAI_SIP_TRANSPORT` must agree.
  Changing one without the other sends the INVITE to a port that does not speak that transport.
- xAI accepts G.711 μ-law, G.711 A-law, or G.722 on the media leg.
- **Sinch does not support SRTP on SIP trunking.** xAI's docs do not state whether SRTP is required,
  optional or refused on Direct SIP. Verify this with xAI before going to production. If xAI
  mandates SRTP, this bridge will not connect. This is the one unresolved item in the template.

## Configuration

| Variable | Description | Default |
|---|---|---|
| `VOICE_SERVICE_ID` | Voice API v2 service that delivers `call.*` webhooks to this function | *(set at deploy)* |
| `XAI_SIP_NUMBER` | Agent number override, E.164. Set only when the number registered with xAI differs from the number callers dial. | *(optional, falls back to the dialled number)* |
| `XAI_SIP_DOMAIN` | xAI SIP host that receives the INVITE | `sip.voice.x.ai` |
| `XAI_MAX_CALL_DURATION` | Hard cap on call length in seconds; Grok bills $0.05 per minute of audio | `1800` |
| `XAI_SIP_PORT` | xAI SIP port. 5061 with TLS is what completes the bridge on a live call; a registration reports 5060 but calls on it fail. | `5061` |
| `XAI_SIP_TRANSPORT` | SIP transport for the INVITE: UDP, TCP or TLS. Must match `XAI_SIP_PORT`. | `TLS` |

No secrets are required.

## API endpoints

### `GET /config`

Reports where the agent number comes from. There is no call in scope here, so this can only
report the configured override, not the SIP URI a given call will actually dial.

Named `/config` rather than `/health` because the Sinch runtime maps its own health checks on
`/health`, `/health/ready` and `/health/live`; a controller route on the same path collides with
them.

```json
{
  "status": "ok",
  "agentNumber": null,
  "agentNumberSource": "the number the caller dials",
  "sipDomain": "sip.voice.x.ai",
  "transport": "TLS",
  "timestamp": "2026-08-20T10:00:00Z"
}
```

With `XAI_SIP_NUMBER` set, `agentNumber` carries that value and `agentNumberSource` reads
`"XAI_SIP_NUMBER"` instead. `GetConfig()` in `Function.cs` calls `Voice.cs`'s own
`ConfiguredAgentNumber()` and `AgentSipTransport()`, so this reflects the same values
`ResolveAgentNumber()` and `BuildAgentSipUri()` use to build the actual dial.

Protected with `[Authorize]`: HTTP Basic Auth using your project API key and secret. The voice
webhook on `POST /` is not, because Sinch signs `call.*` events with the voice service secret and the
runtime verifies that signature itself.

## Transfers

**Handing a call to a human is configured on the agent, not implemented in this function.**

In the xAI Voice Agent Builder you give the agent a transfer tool and a destination. When a caller
asks for a person, the agent calls that tool and xAI issues the SIP REFER itself
(`POST /v1/realtime/calls/{call_id}/refer`, from xAI's side of the call).

That is the right place for it. The agent is holding the conversation and knows when escalation is
warranted; this controller sees only the INVITE. An escalation endpoint here would be guessing, and
it would have to trust a call-id mapping harvested from an unauthenticated webhook, which is a
liability rather than a feature.

## Outbound calls

**This template is inbound only, deliberately.** xAI publishes no API for originating a call. SIP is
documented purely as inbound trunking: your carrier sends the INVITE to xAI. The only endpoints xAI
exposes for a live call are `refer` and `hangup`, and both need a `call_id` that exists only once a
call has already arrived.

That rules out the shape `11labs-leadgen` uses, where ElevenLabs originates the call itself through
the Sinch trunk and Sinch bridges SIP → PSTN.

If you need outbound, the workable pattern is `Context.Voice.BridgeAsync()`: one leg to the
customer's number, a second to the Grok SIP URI, both joined to the same bridge. It is not
implemented here because it has not been verified end to end.

## Costs

xAI bills **$0.05 per minute of audio** for the agent, on top of your Sinch PSTN leg. The additional
~$0.01/min xAI quotes applies to *their* provisioned numbers, not to a BYO trunk. `LogCallEnded` logs
an estimate whenever `call.hangup` reaches the function — see the teardown note under "How it works"
for when it does not. It reads `callDurationSeconds`, falls back to `duration`, and warns with the
keys the payload did carry if neither is there.

## Troubleshooting

**Calls connect to Sinch but never reach Grok**

- Confirm the Sinch number callers dial is the same one registered with xAI. If it isn't, set
  `XAI_SIP_NUMBER` to the number registered with xAI, in E.164 with a leading `+`
- Check `GET /config` returns `"status": "ok"` and the domain you expect
- Confirm the number at xAI has `origin: byo_trunk` and an agent attached
- Confirm your SIP auth matches: correct CIDR ranges, or digest credentials set at both ends
- Confirm `XAI_SIP_PORT` and `XAI_SIP_TRANSPORT` agree with each other, 5061 with TLS, 5060 with
  TCP or UDP

**Nothing reaches the function at all**

- Confirm `VOICE_SERVICE_ID` names a v2 service and that service's webhook points at this function.
  A number still bound to a v1 application sends `ice`, which this template answers with an empty
  200 and no bridge

**The call drops immediately after answer**

- Check the codec. xAI accepts G.711 μ-law, G.711 A-law and G.722 only
- Check SRTP, see the CRITICAL section above. This is the most likely cause

**The agent will not transfer to a human**

- Transfer is an agent tool, not a function endpoint. Check the tool is enabled on the agent in the
  xAI Voice Agent Builder, and that its destination is right
- Confirm the agent's prompt actually tells it when to escalate

## Security best practices

- Don't add an escalation endpoint that trusts a call id supplied by an unauthenticated caller
- Don't put xAI credentials in `appsettings.json`. This template needs none at runtime, and the key
  in the registration `curl` above belongs in your shell, for that one-time call
- Keep `XAI_MAX_CALL_DURATION` low enough to cap runaway spend
- Lock the SIP number down with an IP allowlist or digest auth so only your trunk can reach the agent
- Treat the `dispatch_signing_secret` as a secret if you ever add a webhook receiver

## Additional resources

- [xAI speech-to-speech docs](https://docs.x.ai/developers/model-capabilities/audio/voice-agent)
- [xAI SIP guide](https://docs.x.ai/developers/model-capabilities/audio/voice-agent/sip)
- [Voice Agent Builder announcement](https://x.ai/news/grok-voice-agent-builder)
- [Sinch Voice API v2 reference](https://developers.sinch.com/docs/voice-2.0/api-reference/voice)

## Support

For Sinch Functions issues, contact Sinch support. For agent behaviour, prompts, transfer tools and
SIP number registration, contact xAI.

## License

MIT
