# AI customer support (ElevenLabs)

Connects inbound calls on a Sinch number to an ElevenLabs conversational AI agent over Voice API v2. With `ESCALATION_PHONE` set, a DTMF menu sits in front of the agent and offers a way to reach a person at that number instead; without it, the call goes straight to the agent. Two webhooks let you personalise the conversation per caller and receive the transcript after the call.

## How it works

`FunctionController` extends `SinchVoiceController`. The Voice service posts every `call.*` event for the number to `POST /`, and the runtime dispatches them to the `On*` virtuals by event name.

`OnIncoming` answers the call. With `ESCALATION_PHONE` set it runs a menu whose options carry their own flows, so the platform resolves the digit itself and never has to come back for a decision:

```csharp
protected override CallFlow OnIncoming(Call call, CommandBuilder builder)
{
    var escalationPhone = EscalationPhone();

    if (escalationPhone is not string phone)
    {
        return ConnectToAgent(builder.Answer(), AgentNumber(call));
    }

    return builder
        .Answer()
        .Menu("main", menu => menu
            .Prompt("Welcome to our customer support line. Press 1 to speak with our AI assistant, or press 0 to reach a person.")
            .AddOption("0", c => c.Say("Connecting you now.").DialPhone(phone, new BridgeToOptions { LegName = "escalation" }))
            .AddOption("1", c => ConnectToAgent(c, AgentNumber(call)))
            .OnFail(c => c.Say("No input received. Goodbye.").Hangup()));
}
```

With no `ESCALATION_PHONE` there is no human to offer, so the call skips the menu and goes straight to `ConnectToAgent`.

`call.hangup` and `call.failed` reach `OnCompleted`, which logs the outcome. Anything else — including `call.menu`, since the menu already resolved the input — answers 204.

Only a `call.incoming` response may name the inbound leg, and it does so automatically: `builder.Answer()` names it `caller`, so `ConnectToAgent`/`DialAgent` and the escalation `DialPhone` can bridge to it and tear it down without any leg name ever being hand-written.

## Reaching the agent

Pressing `2` calls `ConnectToAgent`, which dials the agent in with `DialAgent`:

```csharp
builder.DialAgent(AgentProvider.ElevenLabs, number, new DialAgentOptions { MaxDuration = 3600 });
```

`DialAgent` is the runtime's own answer/bridge/dial/teardown sequence for a SIP-based AI agent — it bridges to whichever leg is already live (the inbound leg from `OnIncoming`, or the live leg the menu option already knows about) and ends both legs together, however either one goes away. Called from inside the menu option's own lambda, it never needs to be told which leg is live and never renames one — that inference, and the "never rename a live leg" rule, are the runtime's job, not the template's.

ElevenLabs routes an inbound SIP call by the **number** in the user part, not by agent id: whichever agent is attached to that number in ElevenLabs answers. `ELEVENLABS_AGENT_ID` decides which agent auto-configuration attaches to the number, nothing more.

`AgentNumber` picks that number in order: `ELEVENLABS_SIP_NUMBER`, then the number auto-configuration imported and recorded on `AgentState`, then the number the caller dialled (`call.to.phone.number`). The dialled number comes last because auto-configuration imports exactly one number into ElevenLabs — on an application holding several, the one the caller happened to dial need not be the one with an agent behind it.

With no number from any of the three — auto-configuration off, no `ELEVENLABS_SIP_NUMBER` and an event carrying no dialled number — `ConnectToAgent` returns a spoken apology and a hangup rather than dialling an address with an empty user part.

## Escalating to a person

Set `ESCALATION_PHONE` and pressing `0` dials that number over PSTN, bridged to the caller the same way:

```csharp
c.Say("Connecting you now.").DialPhone(phone, new BridgeToOptions { LegName = "escalation" });
```

`ESCALATION_PHONE` is trimmed before use; blank counts as unset. A value that doesn't look like an E.164 number (`+` followed by 6-15 digits) is treated as unset too, with one warning logged, rather than dialling something the platform would reject. With `ESCALATION_PHONE` unset, the menu never mentions `0` and there's no `0` branch to match — the call goes straight to the agent.

## Configuration

Set the variables in `appsettings.json` and store the API key with `sinch secrets`.

| Setting | Required | Default | Description |
|---------|----------|---------|-------------|
| `ELEVENLABS_AGENT_ID` | yes | | Agent ID from Conversational AI, Your Agent, Settings |
| `ELEVENLABS_AUTO_CONFIGURE` | no | `true` | Imports the Sinch SIP trunk and number into ElevenLabs on startup and attaches the agent to that number. Set it to `false` only if you import them yourself |
| `ELEVENLABS_SIP_NUMBER` | no | | The number the agent is reached on, in E.164. Overrides the number auto-configuration imported; set it when you import the number yourself |
| `VOICE_SERVICE_ID` | no | | Voice API v2 service delivering `call.*` events; the platform supplies it on deploy |
| `ESCALATION_PHONE` | no | | Phone number a caller reaches by pressing 0, in E.164. Leave empty to offer the AI assistant only |
| `ELEVENLABS_API_KEY` (secret) | yes | | ElevenLabs API key from elevenlabs.io, starts with `sk_` |

With auto-configuration left on there is nothing to set up in the ElevenLabs dashboard: the number is imported as a `sip_trunk` number, the agent is attached to it, and the number is recorded for `AgentNumber` to dial. Turn it off and you must import the number and attach the agent by hand under Phone Numbers, then name that number in `ELEVENLABS_SIP_NUMBER` — otherwise calls reach ElevenLabs with no agent behind the number.

Sinch does not support SRTP on SIP trunking connections, which is why auto-configuration imports the trunk with media encryption disabled. Import it yourself and that is the one setting to get right, or the agent leg never comes up.

## The menu

The menu only exists when `ESCALATION_PHONE` is set — otherwise there's nothing behind `0` and the call skips straight to the agent instead of offering a menu with one option.

`InputTimeout(5)`, `RepeatCount(2)` and `MaxLength(1)` give the caller five seconds to press a single digit, with two repeats before `OnFail` runs. Options are evaluated in the order they are written, first match wins, so a new option is one more `AddOption` in the chain — no second handler to keep in step. `AddOption` is for a literal digit like these; reach for `Match` instead only for a genuine regular expression.

Write numeric keys in ascending order. `matches` is a JSON object, and the Node runtime's `JSON.stringify` reorders integer-like keys ascending whatever order they were added in, so ascending keys are what make a menu mean the same thing in both runtimes.

## Webhooks

`MyAgentWebhooksController` extends `AgentController` and exposes the two ElevenLabs webhooks. Register both in the ElevenLabs dashboard against the deployed function host. For the post-call webhook, open https://elevenlabs.io/app/developers/webhooks, add `https://<your-function-host>/webhook/elevenlabs/post-call`, then enable it and save. Neither route is authenticated by the runtime, so in production restrict them to ElevenLabs' egress addresses or verify the request signature before trusting the payload.

`POST /webhook/elevenlabs/conversation-init` runs before the agent speaks. ElevenLabs sends the caller id, agent id and conversation id, and the response supplies the dynamic variables the agent prompt can reference as `{{variable_name}}`. The template returns `caller_id` and a `customer_name` of "valued customer"; replace that with a lookup:

```csharp
var customer = await _customers.FindByPhoneAsync(request.CallerId);

return Ok(new ConversationInitResponse
{
    Type = "conversation_initiation_client_data",
    DynamicVariables = new Dictionary<string, object>
    {
        ["customer_name"] = customer?.Name ?? "valued customer",
        ["account_tier"] = customer?.Tier ?? "standard"
    }
});
```

`POST /webhook/elevenlabs/post-call` fires after the call with `webhook.Data` carrying the conversation id, `Metadata.CallDurationSecs`, `Status`, the `Transcript` turn list and `Analysis` (`CallSuccessful`, `TranscriptSummary`, `EvaluationCriteriaResults`). The template logs the id, duration, status, outcome and turn count, never the transcript text; the insertion point for storing them is marked in `HandlePostCallWebhook`. To pull the same data on demand instead, call `ElevenLabs.GetConversationDetails(conversationId)`.

## Running locally

```bash
dotnet run
```

The server listens on port 3000. `test.http` covers the three call events and both webhooks, or post an event directly:

```bash
curl -X POST http://localhost:3000/ \
  -H "Content-Type: application/json" \
  -d '{
    "event": "call.incoming",
    "call": {
      "callId": "test-123",
      "from": { "type": "PHONE", "phone": { "number": "+15551234567" } },
      "to": { "type": "PHONE", "phone": { "number": "+15558881234" } },
      "direction": "INBOUND"
    }
  }'
```

The response is a `commands` array holding an `answer` and a `menu`, with `"callName": "caller"` alongside it. The webhook endpoints are only reachable from ElevenLabs once the function is deployed, so update the two URLs in the dashboard to the deployed host after the first deploy.

## Reference

- [ElevenLabs conversational AI](https://elevenlabs.io/docs/conversational-ai)
- [ElevenLabs webhooks](https://elevenlabs.io/docs/conversational-ai/webhooks)
- [ElevenLabs phone numbers](https://elevenlabs.io/docs/conversational-ai/guides/conversational-ai-phone-numbers)
- [Sinch Voice API v2](https://developers.sinch.com/docs/voice-2.0/api-reference/voice)
