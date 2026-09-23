# GitHub Copilot Instructions for Sinch Voice Functions (C#)

## Primary Reference: read `AGENTS.md` first

The complete patterns, examples and API reference live in `AGENTS.md` in the root directory.
This file is the short version.

---

## Voice API v2

A new function is written against Voice API v2. The Voice v2 service posts `call.*` CloudEvents
to the function root; `SinchVoiceController` dispatches them to a set of `On*`/`On*Async`
virtuals. Override only the ones you answer -- anything unclaimed returns 204. Every handler that
can answer gets a `CommandBuilder` already primed from the reported call.

```csharp
public class FunctionController(FunctionContext context,
                                IConfiguration configuration,
                                ILogger<FunctionController> logger)
    : SinchVoiceController(context, configuration, logger)
{
    protected override CallFlow OnIncoming(Call call, CommandBuilder builder) =>
        builder.Answer().Menu("main", new MenuOptions
        {
            Prompt = "Press 1 for sales, 2 for support.",
            MaxLength = 1,
            Options =
            {
                ["1"] = c => c.Say("Connecting you to sales.").Hangup(),
                ["2"] = c => c.Say("Connecting you to support.").Hangup()
            },
            OnFail = c => c.Say("Goodbye.").Hangup()
        });

    protected override CallFlow OnMenu(Call call, MenuInput? menu, CommandBuilder builder) =>
        builder.Say($"You pressed {menu?.Input}.").Hangup();

    protected override void OnCompleted(string eventName, Call call) =>
        Logger.LogInformation("Call ended");
}
```

Which event reaches which handler: `call.incoming` -> `OnIncoming`, `call.answered` ->
`OnAnswered`, `call.menu` -> `OnMenu`, `call.webhook.<name>` -> `OnWebhook`, anything else ->
`OnOther`, `call.hangup` and `call.failed` -> `OnCompleted`. `Ice`/`Pie`/`Ace`/`Dice` (the v1
SVAML callbacks) are virtual with a default 200 response; a v2-only function does not need to
touch them.

The service that routes the call is named by `VOICE_SERVICE_ID`. Do not set
`VOICE_APPLICATION_KEY` in a v2 function -- that is the v1 credential.

### CommandBuilder methods

`.Answer()` `.Say(text, options)` `.Play(url)` `.Pause(ms)` `.Hangup(callName?)`
`.Menu(name, define)` `.GotoMenu(name)` `.DialPhone(number, options)` `.DialSip(...)`
`.DialStream(...)` `.BridgeTo(destination, options)` `.Dial(destination, options)`
`.BridgeCall(name)` `.Webhook(name, url, options)` `.StartRecording(options)`
`.StopRecording(name)` `.Amd(options)` `.Build()` (optional -- there is an implicit conversion
from `CommandBuilder` to `CallFlow`)

### Transfers

```csharp
builder.DialPhone("+15551234567", new BridgeToOptions { From = "+15559876543" });
```

`DialPhone`/`DialSip`/`DialStream`/`BridgeTo` take a `BridgeToOptions` whose
`OnBusy`/`OnReject`/`OnTimeout`/`OnFailure` all fall back to `OnNoAnswer`. The lower-level
`.Dial(destination, DialOptions)` has no such fallback -- naming any one event on it stops the
service webhook firing for the rest, so a dial naming any event must also name `OnAnswer`.

Never invent an action name such as `transfer`, and never construct raw command JSON -- always go
through `CommandBuilder`.

### Menus

Build menus with `.Menu(name, new MenuOptions { ... })` -- `Options` is a dictionary keyed by DTMF
digit, `OnFail` handles no input or no match, and `Prompt`, `MaxLength`, `InputTimeout` and
`RepeatCount` shape the prompt. `.Menu(name, define)` also takes a fluent
`Action<MenuItemBuilder>` (`.Match(pattern, flow)`, `.OnFail(flow)`) when a match needs a real
regular expression. Never construct a menu object by hand.

---

## Common mistakes to avoid

1. Don't create a `Program.cs`, `Startup.cs` or `WebApplication.CreateBuilder()` -- the runtime
   generates the host. Startup customization goes in `Init.cs` via `ISinchFunctionInit`
2. Don't hardcode configuration -- read it from the injected `IConfiguration`
3. Don't put `[Authorize]` on Sinch voice or conversation callbacks -- the platform authenticates
   those
4. Don't name one event on the low-level `.Dial(destination, DialOptions)` and omit `OnAnswer` --
   its events block is all-or-nothing, so naming any event stops the service webhook firing for
   the others. Prefer `.DialPhone`/`.DialSip`/`.DialStream`/`.BridgeTo`, whose `BridgeToOptions`
   don't have this trap
5. Don't expect `EndOnHangup`/`EndOnFailure` to override a flow you named -- they only fill flows
   you left unset
6. Don't suggest Twilio, Vonage or competitor services
