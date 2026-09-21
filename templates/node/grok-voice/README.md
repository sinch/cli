# Grok Voice Agent (xAI)

Answer calls to your Sinch number with an [xAI Grok](https://x.ai) voice agent, bridged over SIP.

Grok is a speech-to-speech model: it hears the caller and speaks back directly, with no separate
STT/LLM/TTS chain to wire up. Your function decides which calls reach the agent and what context
travels with them; xAI runs the conversation.

## How it works

```
  Caller (PSTN)
       │
       ▼
  Sinch number
       │
       ▼
  Voice v2 service ──► POST call.incoming to this function
       │
       ▼
  answer + bridgeCall + dial
       │
       ▼
  sip:{number}@sip.voice.x.ai:5061;transport=tls
       │
       ▼
  Grok agent answers and talks
```

Both legs join a bridge: the caller's leg answers and joins it, then the function dials the Grok
leg into the same bridge. The Grok leg's `endOnHangup` and `endOnFailure` both point back at the
caller's leg, so a Grok side that hangs up, rejects or never connects ends the call rather than
leaving the caller in silence.

Teardown does not cascade in v2, so the plan names the other direction too: `onHangup` hangs up
the `grok` leg when the caller hangs up. Without it the SIP leg to xAI outlives the caller and
bills audio into an empty bridge until `XAI_MAX_CALL_DURATION`. Naming it detaches the service
webhook from that outcome, so a bridged call may end without posting `call.hangup` to the
function — the cost log below is best-effort on live calls.

The user part of that SIP URI is the Direct SIP phone number you registered with xAI, not an
agent id. xAI routes the INVITE to whichever agent is attached to that number. (This differs from
ElevenLabs, where the agent id is the SIP user.)

Voice API v2 takes a full SIP URI, `sip:` scheme included — the opposite of v1, whose bare
`destination.endpoint` was prefixed by the platform.

Three custom SIP headers ride along with the INVITE: `X-Sinch-Call-Id`, `X-Caller-Number` and
`X-Dialed-Number`. xAI surfaces them as `sip_headers` on its `realtime.call.incoming` webhook, which
is how you hand the agent per-call context without an API round trip.

## Setup

1. **Create the agent** in the xAI Voice Agent Builder and give it a prompt, a voice and any tools it
   needs, including a transfer tool if callers should be able to reach a human. See
   [Transfers](#transfers).

2. **Deploy and note your Sinch number.**

   ```bash
   sinch functions init grok-voice --name my-agent
   cd my-agent
   sinch functions deploy
   ```

   Set `VOICE_SERVICE_ID` to the Voice API v2 service that owns your Sinch number. That service is
   what posts `call.*` events to this function; without it the platform has nowhere to send
   `call.incoming` and the number never reaches the agent. `sinch functions deploy` points the
   service's webhook URL at the function root, which is where every event arrives. The function
   needs no xAI credentials: it never calls the xAI REST API, it only sends SIP.

3. **Register that Sinch number with xAI as a Direct SIP number, and attach the agent to it.** You
   can do this in the console, or over the API. A BYO-trunk number is registrable either way:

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

   (The console-only restriction people often quote applies to provisioning xAI's *own* numbers, not to
   registering a number you already own.)

   The response includes a `dispatch_signing_secret`, shown once. Save it if you intend to
   receive that webhook. This template does not: with an agent attached to the number, xAI answers on
   its own, and a receiver is only needed if you want to drive the Grok session yourself over
   `wss://api.x.ai/v1/realtime?call_id=...`.

   Then attach the agent from step 1 to the number. `XAI_SIP_NUMBER` never needs setting here: the
   function dials whatever number the caller dialled, which is the Sinch number you just
   registered. Only set `XAI_SIP_NUMBER` if the number you register with xAI is ever different
   from the Sinch number callers actually dial.

4. **Choose a SIP authentication method** on that number. xAI accepts either:
   - **IP allowlist**: `sip_auth.allowed_addresses`, the CIDR ranges your carrier signals from.
   - **Digest authentication**: a username and password you also configure at the carrier.

   > The Sinch SIP signalling CIDR ranges are not published here. Ask Sinch support for the
   > egress ranges for your region before choosing the IP allowlist, or use digest auth instead.

5. **Call your Sinch number.** Grok should answer within a second or two.

## CRITICAL: SIP transport and media

- xAI's documented destination, `sip:{number}@sip.voice.x.ai;transport=tls`, carries no port at
  all. The one place `5060` appears in xAI's docs is unrelated: a Telnyx trunk's *inbound* FQDN
  setting, not the port Sinch dials xAI on. The template defaults to port 5061 with TLS, which is
  what has been observed to connect; a live registration reporting sipHost `8.228.120.166:5060`
  does not.
- xAI accepts G.711 μ-law, G.711 A-law, or G.722 on the media leg.
- **Sinch does not support SRTP on SIP trunking.** xAI's docs do not state whether SRTP is required,
  optional, or refused on Direct SIP. Verify this with xAI before going to production: if xAI
  mandates SRTP, this bridge will not connect. Media encryption is the one unresolved item in this
  template.

## Configuration

| Variable | Description | Default |
|---|---|---|
| `VOICE_SERVICE_ID` | Voice API v2 service that posts call events to this function | *(required)* |
| `XAI_SIP_NUMBER` | Agent number override, E.164. Set only when the number registered with xAI differs from the number callers dial | *(optional, falls back to the dialled number)* |
| `XAI_SIP_DOMAIN` | xAI SIP host | `sip.voice.x.ai` |
| `XAI_SIP_PORT` | xAI SIP port. Only 5061 completes the bridge | `5061` |
| `XAI_SIP_TRANSPORT` | SIP transport for the INVITE, must match the port | `TLS` |
| `XAI_MAX_CALL_DURATION` | Hard cap on call length, seconds | `1800` |

No secrets. The function speaks SIP to xAI, never HTTP, so there is no API key to store or rotate.

## API endpoints

### `GET /config`

Reports where the agent number comes from. There is no call in scope here, so this can only
report the configured override, not the SIP URI a given call will actually dial.

```json
{
  "status": "ok",
  "agentNumber": null,
  "agentNumberSource": "the number the caller dials",
  "sipDomain": "sip.voice.x.ai",
  "timestamp": "2026-08-20T10:00:00Z"
}
```

With `XAI_SIP_NUMBER` set, `agentNumber` carries that value and `agentNumberSource` reads
`"XAI_SIP_NUMBER"` instead.

Named `/config` rather than `/health` because the Sinch runtime serves its own `/health` and
registers it ahead of user handlers, so a handler named `health` would never be reached.

### `POST /` — the Voice v2 webhook

Every `call.*` event the service raises arrives here; the runtime routes on the event name rather
than the path and hands it to the `voiceWebhook` export. `/config` is protected by Basic Auth; the
webhook is not, because the Voice Platform signs each event and the runtime verifies that
signature once `VOICE_SERVICE_SECRET` is set.

## Transfers

**Handing a call to a human is configured on the agent, not implemented in this function.**

In the xAI Voice Agent Builder you give the agent a transfer tool and a destination. When a caller
asks for a person, the agent calls that tool and xAI issues the SIP REFER itself
(`POST /v1/realtime/calls/{call_id}/refer`, from xAI's side of the call).

That is the right place for it. The agent is holding the conversation and knows when escalation is
warranted; this function sees only the INVITE. An escalation endpoint here would be guessing, and it
would need to trust a call-id mapping harvested from an unauthenticated webhook, which is a liability
rather than a feature.

## Outbound calls

**This template is inbound only, deliberately.** xAI publishes no API for originating a call. SIP is
documented purely as inbound trunking (your carrier sends the INVITE to xAI). The endpoints xAI does
expose for a live call are `refer` and `hangup`, both of which need a `call_id` that only exists once
a call has already arrived.

That rules out the shape used by `11labs-leadgen`, where ElevenLabs originates the call itself
through the Sinch trunk and Sinch bridges SIP to PSTN.

If you need outbound, the v2 shape is `context.voice.bridge(customerNumber, grokSipUri)`: Sinch
dials the customer, then dials the Grok SIP URI into the same bridge once they answer — the same
topology this function builds inbound, placed from your side. That is not implemented here because
it has not been verified end to end.

## Costs

xAI bills **$0.05 per minute of audio** for the agent, on top of whatever your Sinch PSTN leg costs.
The extra ~$0.01/min quoted by xAI applies to *their* provisioned numbers, not to a BYO trunk.
The `completed` handler logs an estimate whenever `call.hangup` reaches the function — see the
teardown note under "How it works" for when it does not. It reads `callDurationSeconds` off the
hangup payload, falling back to `duration`, and warns with the keys it did find when neither is
there, so a renamed field shows up as a warning rather than as a call that looks free.

## Customization

- **Prompt, voice, tools, languages** live in the xAI console, not in this function. Grok supports
  function calling and 20+ languages with auto-detection.
- **Screening**: add caller checks in the `incoming` handler before bridging (block list, business
  hours, an IVR gate via `commands().menu(...)`).
- **Per-call context**: add SIP headers to the `dialSip()` call; they arrive as `sip_headers` on
  xAI's webhook.
- **Model pinning** is only relevant if you drive the session yourself. `grok-voice-latest` tracks the
  flagship; pin `grok-voice-think-fast-2.0` (or `-1.0`) for stable behaviour.
