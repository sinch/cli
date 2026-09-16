# GitHub Copilot Instructions for Sinch Voice Functions (C#)

## Primary Reference: read `AGENTS.md` first

The complete patterns, examples and API reference live in `AGENTS.md` in the root directory.
This file is the short version.

---

## Voice API v2

A new function is written against Voice API v2. The Voice v2 service posts `call.*` CloudEvents
to the function root; `SinchVoiceController` routes them through `Handlers`. Override it and
claim only the stages you answer -- anything unclaimed returns 204.

```csharp
public class FunctionController(FunctionContext context,
                                IConfiguration configuration,
                                ILogger<FunctionController> logger)
    : SinchVoiceController(context, configuration, logger)
{
    protected override CallHandlers Handlers => new()
    {
        Incoming = request => Task.FromResult<Plan?>(new CommandBuilder()
            .Answer()
            .Menu("main", menu => menu
                .Prompt("Press 1 for sales, 2 for support.")
                .MaxLength(1)
                .Match("1", c => c.Say("Connecting you to sales.").Hangup())
                .Match("2", c => c.Say("Connecting you to support.").Hangup())
                .OnFail(c => c.Say("Goodbye.").Hangup()))
            .Build()),

        Manage = request => Task.FromResult<Plan?>(new CommandBuilder()
            .Say($"You pressed {request.Menu?.Input}.")
            .Hangup()
            .Build()),

        Completed = request =>
        {
            Logger.LogInformation("Call ended");
            return Task.FromResult<Plan?>(null);
        }
    };

    // Still abstract on the base class. Leave it returning 200 in a v2-only function.
    public override Task<IActionResult> Ice(IceCallbackModel callbackData) =>
        Task.FromResult<IActionResult>(Ok());
}
```

Which event reaches which handler: `call.incoming` -> `Incoming`, `call.answered` -> `Answered`,
`call.menu` and unlisted `call.webhook.*` -> `Manage`, `call.hangup` and `call.failed` ->
`Completed`, `call.webhook.<name>` -> `Webhooks["<name>"]`, anything else -> `Fallback`.

The service that routes the call is named by `VOICE_SERVICE_ID`. Do not set
`VOICE_APPLICATION_KEY` in a v2 function -- that is the v1 credential.

### CommandBuilder methods

`.Answer()` `.Say(text, options)` `.Play(url)` `.Pause(ms)` `.Hangup(callName?)`
`.Menu(name, define)` `.GotoMenu(name)` `.Dial(destination, options)` `.BridgeCall(name)`
`.Webhook(name, url, options)` `.StartRecording(options)` `.StopRecording(name)` `.Amd(options)`
`.Build()`

### Transfers

```csharp
new CommandBuilder()
    .Dial(Destination.Phone("+15551234567"),
          new DialOptions { From = Destination.Phone("+15559876543") })
    .Build();
```

Never invent an action name such as `transfer`, and never construct raw command JSON -- always go
through `CommandBuilder`.

### Menus

Build menus inside `.Menu(name, define)`. `.Match(pattern, flow)` handles a DTMF entry and
`.OnFail(flow)` handles no input or no match; `.MaxLength()`, `.InputTimeout()` and
`.RepeatCount()` shape the prompt. Never construct a menu object by hand.

---

## Common mistakes to avoid

1. Don't create a `Program.cs`, `Startup.cs` or `WebApplication.CreateBuilder()` -- the runtime
   generates the host. Startup customization goes in `Init.cs` via `ISinchFunctionInit`
2. Don't hardcode configuration -- read it from the injected `IConfiguration`
3. Don't put `[Authorize]` on Sinch voice or conversation callbacks -- the platform authenticates
   those
4. Don't name one dial event and omit `OnAnswer` -- an events block is all-or-nothing, so naming
   any event stops the service webhook firing for the others
5. Don't expect `EndOnHangup`/`EndOnFailure` to override a flow you named -- they only fill flows
   you left unset. Hang the caller's leg up with `Hangup(callName)`, named via a `Plan` first
6. Don't suggest Twilio, Vonage or competitor services
