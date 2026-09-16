# Debugging C# Sinch Functions

## Visual Studio Code - F5 Debugging

### Option 1: Local Debugging (No Tunnel)
1. Select "Sinch Functions: Debug Local" from the dropdown
2. Press `F5`
3. Function runs locally on http://localhost:3000
4. Test with curl or Postman

### Option 2: Debug with Tunnel (For Voice Callbacks)
1. Select "Sinch Functions: Debug with Tunnel" from the dropdown
2. Press `F5`
3. VS Code automatically:
   - Starts the tunnel via `sinch functions tunnel`
   - Updates Sinch application callbacks
   - Launches your function with debugger attached
4. Your breakpoints work immediately!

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
3. Visual Studio automatically:
   - Runs `sinch functions tunnel --launch-debugger`
   - Sets up the tunnel
   - Attaches debugger to your function
4. Your breakpoints work immediately!

## How It Works

### CLI Commands for Debugging

#### `sinch functions tunnel --port 3000`
Used by VS Code's preLaunchTask to set up tunnel before debugging:
- Starts ngrok tunnel on specified port
- Updates Sinch application callbacks to tunnel URL
- Keeps running until stopped
- Returns immediately after tunnel is ready (for task automation)

#### `sinch functions tunnel --port 3000 --launch-debugger`
Used by Visual Studio 2022 for integrated F5 debugging:
- Sets up ngrok tunnel
- Updates Sinch application callbacks
- Launches `dotnet run` with debugger enabled
- Visual Studio automatically attaches to the child process

#### `sinch functions dev --debug --tunnel`
Traditional approach (still supported):
- Starts the function with debugging enabled
- Sets up tunnel and updates callbacks
- Waits for manual debugger attachment
- Use when you need more control over the process

### Accessing Sinch SDK and Credentials

Functions inherit from `SinchVoiceController`. Voice API v2 delivers `call.*` events to the
function root; override `Handlers` to claim the stages you answer. `Context`, `Configuration`
and `Logger` come from the base class.

```csharp
public class FunctionController(FunctionContext context,
                                IConfiguration configuration,
                                ILogger<FunctionController> logger)
    : SinchVoiceController(context, configuration, logger)
{
    protected override CallHandlers Handlers => new()
    {
        Incoming = async request =>
        {
            var companyName = Configuration["COMPANY_NAME"] ?? "Your Company";
            var callId = request.Call?["callId"]?.ToString() ?? "";
            Logger.LogInformation("Call {CallId}", callId);

            await Context.Cache.Set("lastCall", callId, 300);

            return new CommandBuilder()
                .Answer()
                .Say($"Thanks for calling {companyName}.")
                .Hangup()
                .Build();
        }
    };

    // Still abstract on the base class. Leave it returning 200 in a v2-only function.
    public override Task<IActionResult> Ice(IceCallbackModel callbackData) =>
        Task.FromResult<IActionResult>(Ok());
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

## Troubleshooting

- **Can't start tunnel**: Ensure ngrok is installed and Sinch credentials are configured
- **Port already in use**: Stop any running instances or change port in `appsettings.json`
- **Debugger won't attach**: Check that the correct profile is selected in your IDE
- **Tunnel stops immediately**: Check the CLI output for authentication or network errors