# Simple Voice IVR (C#)

A "Press 1 for Yes, Press 2 for No" menu built on Voice API v2.

## What it does

Voice v2 posts `call.*` events to the function root. `SinchVoiceController` routes them through
`Handlers`, and this function claims three of them:

1. `call.incoming` — answers the call and runs the `main` menu
2. `call.menu` — logs which key the caller pressed
3. `call.hangup` / `call.failed` — logs that the call ended

The menu resolves inside the call. Each match carries its own commands, so pressing 1 or 2 plays a
line and hangs up without another round trip. Two silent or unmatched attempts fall through to
`OnFail`, which says goodbye and hangs up.

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `COMPANY_NAME` | Company name in the greeting | `Your Company` |
| `VOICE_SERVICE_ID` | Voice API v2 service that routes calls to this function | — |
| `VERBOSE` | Enable detailed logging | `false` |

## Call flow

```
call.incoming → answer → menu "main"
                            ├── 1 → say → hangup
                            ├── 2 → say → hangup
                            └── no match, twice → say → hangup
                                      ↓
                                 call.hangup (logged)
```

## Key patterns

**`Handlers`** claims the lifecycle stages the function answers. An event no handler claims
answers 204:

```csharp
protected override CallHandlers Handlers => new()
{
    Incoming = _ => Task.FromResult<Plan?>(
        new CommandBuilder().Answer().Say("Thanks for calling.").Hangup().Build())
};
```

**`CommandBuilder.Menu`** builds the menu and the flow behind every key. Matches are evaluated in
the order they are written, first match winning:

```csharp
new CommandBuilder()
    .Answer()
    .Menu("main", menu => menu
        .Prompt("Press 1 for yes, press 2 for no.")
        .RepeatPrompt("Press 1 for yes, or press 2 for no.")
        .InputTimeout(5)
        .RepeatCount(2)
        .MaxLength(1)
        .Match("1", flow => flow.Say("You pressed yes.").Hangup())
        .OnFail(flow => flow.Say("Goodbye.").Hangup()))
    .Build();
```

## Customizing

- Change the prompts in the `.Prompt()` and `.RepeatPrompt()` calls
- Add options with more `.Match()` calls — write numeric keys in ascending order so the menu means
  the same thing in the Node runtime, where JSON object keys are reordered
- Give an option more than one digit with `.MaxLength()`, and end input early with `.TerminatedBy("#")`
- Hand a branch off to another menu with `.GotoMenu()` instead of hanging up

## Voice v1 (legacy)

`Context.Voice` is Voice API v2. The previous generation is still reachable as `Context.Voice.V1`,
which is non-null only when `VOICE_APPLICATION_KEY` and `VOICE_APPLICATION_SECRET` are set. Use it
for the application-key surface v2 does not cover, such as conferences. The v1 `ice`, `ace`, `pie`
and `dice` callbacks and the SVAML builders still work; new IVRs should not start there.

## Resources

- [Sinch Voice API Reference](https://developers.sinch.com/docs/voice-2.0/api-reference/voice)
- [Voice API v2 getting started](https://developers.sinch.com/docs/voice-2.0/getting-started)
