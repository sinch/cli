# AI lead generation (ElevenLabs)

Outbound calls in which an ElevenLabs conversational AI agent speaks to whoever answers. Your code decides who to call and supplies the facts the agent should know; ElevenLabs runs the conversation and posts back a transcript when the call ends. It suits lead qualification, appointment reminders, surveys and delivery updates.

The template is built on Voice API v2. `POST /call/make` places the call through `Context.Voice`: Sinch dials the customer first, and only once they answer does it dial a second leg by SIP into ElevenLabs and bridge the two together. A number nobody picks up therefore costs nothing on the ElevenLabs side. `Voice.cs` handles the `call.*` events — `call.incoming` answers a caller who rings the campaign number back and bridges them to the same agent, and `call.hangup`/`call.failed` close the call out.

With `ELEVENLABS_AUTO_CONFIGURE` left at `true` the function imports the SIP trunk and the number into ElevenLabs on startup, so there is no phone number to configure by hand.

## Configuration

| Key | Type | Required | Description |
|-----|------|----------|-------------|
| `ELEVENLABS_AGENT_ID` | variable | yes | Agent ID, found under Conversational AI, Your Agent, Settings |
| `ELEVENLABS_AUTO_CONFIGURE` | variable | no, defaults to `true` | Configures the ElevenLabs integration on startup. Set it to `false` only if you import SIP trunks into ElevenLabs yourself |
| `ELEVENLABS_PHONE_NUMBER_ID` | variable | no | ElevenLabs phone number ID such as `phnum_abc123`. Auto-configuration writes it back on startup |
| `ELEVENLABS_SIP_NUMBER` | variable | only with auto-configuration off | The number you imported into ElevenLabs, in E.164. It is the SIP user part ElevenLabs routes on, and the caller ID outbound calls present |
| `VOICE_SERVICE_ID` | variable | no | Voice v2 service that owns the calls. Set it and a correctly signed `call.*` webhook from any other service is refused |
| `ELEVENLABS_API_KEY` | secret | yes | ElevenLabs API key from elevenlabs.io, starts with `sk_` |
| `CALL_API_USERNAME` | variable | yes | Username callers must send as HTTP Basic Auth to `POST /call/make` |
| `CALL_API_PASSWORD` | secret | yes | Password paired with `CALL_API_USERNAME` |

Auto-configuration records the imported number, so nothing else is needed while it is on. Turn it off and the function has no number to dial ElevenLabs on: set `ELEVENLABS_SIP_NUMBER` to the number you imported yourself, or `/call/make` answers 500 and inbound callers hear that the service is not configured.

Placing a call also needs the project Access Key pair — `PROJECT_ID`, `PROJECT_ID_API_KEY` and `PROJECT_ID_API_SECRET`. A deployed function is given them by the platform.

The variables live in `appsettings.json`. The API key and the call API password are secrets and belong in user-secrets instead:

```bash
dotnet user-secrets set "ELEVENLABS_API_KEY" "sk_your_api_key_here"
dotnet user-secrets set "CALL_API_PASSWORD" "a_long_random_password"
```

`sinch functions deploy` reads them from user-secrets and stores them as deployment secrets.

## Endpoints

### POST /call/make

Places a call. The endpoint is protected by HTTP Basic Auth: send `CALL_API_USERNAME` and `CALL_API_PASSWORD` as the credentials, or the request is answered with 401 and a `WWW-Authenticate` challenge. Until both settings hold a value the endpoint refuses every request, so an unconfigured deployment cannot place calls.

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

Receives the transcript, metadata and analysis once a call completes. The handler logs the conversation ID, duration, status, turn count and AI summary, and carries commented examples for persisting the record and reading `DataCollectionResults` and `EvaluationCriteriaResults`.

Register the URL under Agent Settings, Webhooks in ElevenLabs and enable post-call events:

```
https://<function-name>.fn-<environment>.sinch.com/webhook/elevenlabs/post-call
```

### GET /health

Returns `status`, a `configured` flag and a UTC timestamp. `configured` is true once an agent ID is set and a number has been imported into ElevenLabs.

### Voice v2 events

Voice v2 delivers `call.*` events to the function root, not to `/ice` or `/dice`. `call.incoming` is answered with an `answer`, `bridgeCall` and `dial` plan; `call.hangup` and `call.failed` are logged and answered 204. The legacy `/ice` endpoint is still present because the base controller requires it, and does nothing.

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
  -u "$CALL_API_USERNAME:$CALL_API_PASSWORD" \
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
