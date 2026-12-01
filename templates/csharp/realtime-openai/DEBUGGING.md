# Debugging C# Sinch Functions

## Visual Studio Code - F5 Debugging

### Option 1: Local Debugging (No Tunnel)
1. Select "Sinch Functions: Debug Local" from the dropdown
2. Press `F5`
3. Function runs locally on http://localhost:3000
4. Test with curl or Postman

### Option 2: Debug with Tunnel (for Voice and Conversation callbacks)
1. Select "Sinch Functions: Debug with Tunnel" from the dropdown
2. Press `F5`
3. The configuration sets `SinchTunnel=true`, so the runtime opens a public tunnel itself when
   it starts. For a Conversation function with `Webhooks:AutoConfigureConversation` on, it points
   the app's deployed webhook at the tunnel while it runs and points it back when the tunnel
   closes. Deploy once first: with nothing deployed it logs "deploy your function first" and
   changes nothing.
4. Breakpoints work as in Option 1.

### Option 3: Hot Reload Development
1. Select "Sinch Functions: Hot Reload"
2. Press `F5`
3. Code changes automatically restart the function
4. Great for rapid iteration

## Visual Studio 2022 - F5 Debugging

### Option 1: Local Debugging
1. Open the `.csproj` file in Visual Studio
2. Select "Sinch Functions: Debug Local" profile
3. Press `F5`
4. Function runs locally with full debugging

### Option 2: Debug with Tunnel
1. Select "Sinch Functions: Debug with Tunnel" profile
2. Press `F5`
3. The profile sets `SinchTunnel=true`; the runtime opens the tunnel as in the VS Code option
   above.

## How It Works

### `dotnet run` and the launch profiles

`dotnet run` with no `--launch-profile` uses the first profile in
`Properties/launchSettings.json`, which is "Sinch Functions: Debug Local" (no tunnel). To run with
the tunnel from a terminal:

```bash
dotnet run --launch-profile "Sinch Functions: Debug with Tunnel"
```

### `sinch functions dev`

```bash
sinch functions dev              # run locally on :3000 (--port, --debug)
sinch functions dev --tunnel     # also open a public tunnel URL for webhook testing
```

### Which configuration wins locally

`dotnet run` and F5 inherit your whole shell environment, and environment variables override
`appsettings.json`. An exported `PROJECT_ID`, `PROJECT_ID_API_KEY` or `CONVERSATION_*` from
another project therefore wins over this project's settings. `sinch functions dev` passes on only
`SINCH_*`, `ASPNETCORE_*`, `DOTNET_*`, `npm_*` and system variables, so `appsettings.json` decides there.
If calls go to the wrong project or app, check `env | grep -E 'PROJECT_ID|CONVERSATION_'`.

### Accessing Sinch SDK and Credentials

Functions inherit from `SinchVoiceController`. Voice API v2 delivers `call.*` events to the
function root; override the `On*`/`On*Async` virtuals to claim the stages you answer. `Context`,
`Configuration` and `Logger` come from the base class.

```csharp
public class FunctionController(FunctionContext context,
                                IConfiguration configuration,
                                ILogger<FunctionController> logger)
    : SinchVoiceController(context, configuration, logger)
{
    protected override async Task<CallFlow> OnIncomingAsync(Call call, CommandBuilder builder)
    {
        var companyName = Configuration["COMPANY_NAME"] ?? "Your Company";
        Logger.LogInformation("Call {CallId}", call.CallId);

        await Context.Cache.Set("lastCall", call.CallId, 300);

        return builder
            .Answer()
            .Say($"Thanks for calling {companyName}.")
            .Hangup();
    }
}
```

`Context.Voice` is the Voice v2 client -- `CallAsync`, `CallWithStreamAsync`, `SendAsync`. It
authenticates with the project Access Key pair (`PROJECT_ID`, `PROJECT_ID_API_KEY`,
`PROJECT_ID_API_SECRET`). The v1 client is `Context.Voice.V1`, non-null only when
`VOICE_APPLICATION_KEY` and `VOICE_APPLICATION_SECRET` are set.

`call.*` events are signed: `Authorization: service <serviceId>:<signature>` plus
`x-timestamp`. The runtime verifies that signature once `VoiceServiceSecret` /
`VOICE_SERVICE_SECRET` is set; while it is unset -- Sinch does not expose a service's secret yet
-- the request is allowed with one warning per process, so an unsigned local `curl` still
reaches the handler.

Messaging functions derive from `SinchConversationController` instead. Conversation callbacks
arrive at `POST /webhook/conversation`; override the handler you need:

```csharp
using Sinch.Conversation.Hooks;

public class FunctionController(FunctionContext context,
                                IConfiguration configuration,
                                ILogger<FunctionController> logger)
    : SinchConversationController(context, configuration, logger)
{
    public override async Task<IActionResult> MessageInbound(MessageInboundEvent inbound)
    {
        var text = inbound.GetText();
        if (string.IsNullOrEmpty(text)) return Ok();

        await Context.Conversation!.Messages.Send(Reply(inbound, $"You said: {text}"));
        return Ok();
    }
}
```

Conversation callbacks are signed with the webhook secret (`x-sinch-webhook-signature`, plus
`-nonce` and `-timestamp`). Deploy sets that secret as `CONVERSATION_WEBHOOK_SECRET` on the
function and on the app's webhook, and the deployed runtime checks the signature.

## Troubleshooting

- **Can't start tunnel**: Check the Sinch credentials (`PROJECT_ID`, `PROJECT_ID_API_KEY`, `PROJECT_ID_API_SECRET`) and the runtime log
- **Port already in use**: Stop any running instances or change port in `appsettings.json`
- **Debugger won't attach**: Check that the correct profile is selected in your IDE
- **Tunnel stops immediately**: Check the CLI output for authentication or network errors