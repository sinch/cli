# AI lead generation (ElevenLabs)

Outbound calls in which an ElevenLabs conversational AI agent speaks to whoever answers. Your code decides who to call and supplies the facts the agent should know; ElevenLabs runs the conversation and posts back a transcript when the call ends. It suits lead qualification, appointment reminders, surveys and delivery updates.

The template is built on Voice API v2. `POST /call/make` places the call with `Context.Voice.CallAsync`: Sinch dials the customer first, and only on `OnAnswer` does it dial a second leg into ElevenLabs with `DialAgent` and bridge the two together. A number nobody picks up therefore costs nothing on the ElevenLabs side. `Voice.cs` handles the `call.*` events for the campaign number itself: `OnIncoming` answers a caller who rings it back and bridges them to the same agent with `DialAgent`, and `OnCompleted` (`call.hangup`/`call.failed`) just logs the outcome.

With `ELEVENLABS_AUTO_CONFIGURE` left at `true` the function imports the SIP trunk and the number into ElevenLabs on startup, so there is no phone number to configure by hand.

## Configuration

| Key | Type | Required | Description |
|-----|------|----------|-------------|
| `ELEVENLABS_AGENT_ID` | variable | yes | Agent ID, found under Conversational AI, Your Agent, Settings |
| `ELEVENLABS_AUTO_CONFIGURE` | variable | no, defaults to `true` | Configures the ElevenLabs integration on startup. Set it to `false` only if you import SIP trunks into ElevenLabs yourself |
| `ELEVENLABS_SIP_NUMBER` | variable | only with auto-configuration off | The number you imported into ElevenLabs, in E.164. It is the SIP user part ElevenLabs routes on, and the caller ID outbound calls present |
| `VOICE_SERVICE_ID` | variable | no | Voice v2 service that owns the calls. Set it and a correctly signed `call.*` webhook from any other service is refused |
| `ADMIN_USER` | variable | no | Username for a separate HTTP Basic Auth login to `POST /call/make`, alongside the project's own API credentials |
| `ELEVENLABS_API_KEY` | secret | yes | ElevenLabs API key from elevenlabs.io, starts with `sk_` |
| `ADMIN_PASSWORD` | secret | no | Password paired with `ADMIN_USER` |

Auto-configuration records the imported number, so nothing else is needed while it is on. Turn it off and the function has no number to dial ElevenLabs on: set `ELEVENLABS_SIP_NUMBER` to the number you imported yourself, or `/call/make` answers 500 and inbound callers hear that the service is not configured.

The variables live in `appsettings.json`. The API key is a secret and belongs in user-secrets instead:

```bash
dotnet user-secrets set "ELEVENLABS_API_KEY" "sk_your_api_key_here"
```

`sinch functions deploy` reads it from user-secrets and stores it as a deployment secret.

## Authentication

`POST /call/make` is guarded by `[Authorize]`, the runtime's standard admin pattern. It accepts HTTP Basic Auth against either the project's own Access Key pair (`PROJECT_ID_API_KEY`/`PROJECT_ID_API_SECRET`, given to every deployed function by the platform) or an `ADMIN_USER`/`ADMIN_PASSWORD` pair the function sets for a separate human login. The runtime fails closed: with neither credential pair configured — locally or deployed — the route is never authenticated, so an unconfigured deployment cannot place calls. A browser hitting the route without credentials is bounced to the runtime's built-in `/login` page; anything else (curl, a script) gets a 401 with no `WWW-Authenticate` challenge.

For local development, set an admin pair to exercise the endpoint before a project key pair exists:

```bash
dotnet user-secrets set "ADMIN_USER" "admin"
dotnet user-secrets set "ADMIN_PASSWORD" "local-dev-password"
```

## Endpoints

### POST /call/make

Places a call. The endpoint is protected by `[Authorize]` — send the project's Access Key pair or an `ADMIN_USER`/`ADMIN_PASSWORD` pair as HTTP Basic Auth credentials, or the request is answered with 401. See [Authentication](#authentication).

`phoneNumber` is required and must be E.164; a leading `+` is added if the value starts with a digit. `variables` is optional and carries the per-call facts the agent should know.

```json
{
  "phoneNumber": "+15551234567",
  "variables": {
    "customer_name": "John Doe",
    "appointment_date": "March 15th"
  }
}
```

A successful call returns the Voice v2 session:

```json
{
  "success": true,
  "message": "Outbound call initiated",
  "sessionId": "01AN4Z07BY79KA1307SR9X4MV3"
}
```

Missing or wrong credentials return 401. A missing phone number returns 400, and so does a variable name or value carrying a line break, since variables become SIP headers. No number imported into ElevenLabs returns 500, and a Voice API rejection returns 502.

### POST /webhook/elevenlabs/post-call

Receives the transcript, metadata and analysis once a call completes. The handler logs the conversation ID, duration, status, and turn count, never the transcript text or the AI summary, and carries commented examples for persisting the record and reading `DataCollectionResults` and `EvaluationCriteriaResults`.

Register the URL under Agent Settings, Webhooks in ElevenLabs and enable post-call events:

```
https://<function-name>.fn-<environment>.sinch.com/webhook/elevenlabs/post-call
```

### Voice v2 events

Voice v2 delivers `call.*` events to the function root, not to `/ice` or `/dice`. These only fire for someone ringing the campaign number back: `OnIncoming` answers with `DialAgent`, and `OnCompleted` (`call.hangup`/`call.failed`) just logs the outcome. An outbound call from `/call/make` names its own `OnAnswer` inline, so the platform never falls back to the service webhook for it.

## Personalizing the conversation

Each entry in `variables` rides the SIP INVITE as an `X-` header, and ElevenLabs exposes inbound custom headers to the agent prefixed with `sip_`. So a request carrying `customer_name` reaches the prompt as `{{sip_customer_name}}`:

```
You are calling {{sip_customer_name}} from {{sip_company_name}}.
Tell them about our {{sip_product_name}} and mention discount code
{{sip_discount_code}} for 20% off their first purchase.
```

`X-Call-ID` and `X-Caller-ID` are reserved by ElevenLabs and map to `system__call_sid` and `system__caller_id`, so avoid `call_id` and `caller_id` as variable names.

## SIP trunk media encryption

The agent leg is dialled to `sip.rtc.elevenlabs.io:5060` over TCP. Sinch does not support SRTP on SIP trunking connections, so if media encryption is enabled on the ElevenLabs SIP trunk the leg fails to connect. Under Phone Numbers, SIP Trunking in ElevenLabs, set media encryption or SRTP to off and use G.711 (PCMU/PCMA). TLS for signaling is supported.

## Running locally

```bash
dotnet run
```

The dev server listens on port 3000. `test.http` holds ready-made requests for each endpoint, the three `call.*` events and simulated post-call webhooks. The same call by hand:

```bash
curl -X POST http://localhost:3000/call/make \
  -u admin:local-dev-password \
  -H "Content-Type: application/json" \
  -d '{"phoneNumber": "+15551234567", "variables": {"customer_name": "John Doe"}}'
```

## Deploying

```bash
sinch functions deploy --name my-lead-gen --env dev
```

Update the ElevenLabs webhook URL to the deployed host afterwards.

## Reference

- [ElevenLabs conversational AI](https://elevenlabs.io/docs/conversational-ai)
- [ElevenLabs SIP trunking](https://elevenlabs.io/docs/eleven-agents/phone-numbers/sip-trunking)
- [Sinch Voice API](https://developers.sinch.com/docs/voice)
- [Sinch Functions](https://developers.sinch.com)
