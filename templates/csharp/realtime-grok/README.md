# Realtime Voice: Grok

A voice agent using xAI's Grok realtime API, a native audio model that takes audio in and sends
audio out with no separate speech-to-text or text-to-speech step.

## How it works

`RestaurantAgent` registers with `AddRealtimeAgent<RestaurantAgent>` in `Init.cs`, wired to Grok
with `UseGrok()`. `FunctionController.OnIncoming` returns `agent.Connect(call, builder)`, which
builds the whole call plan: it answers the caller, bridges them to a STREAM leg pointed at this
function's own `/stream` WebSocket, and tears both legs down together -- `RestaurantAgent.cs`
only supplies the business logic: the prompt, the tools, and what happens when the call ends. The
runtime's Grok adapter owns the vendor socket, tool dispatch, and barge-in. The prompt and
greeting are plain strings in `RestaurantAgent.cs`. Calls end after 30 minutes unless
`MAX_CALL_DURATION` is set.

## Tools

`check_availability` and `book_table` are `[AgentTool]` methods on `RestaurantAgent` -- edit them,
or add more, to fit your business. `hangup_call` and, when `TRANSFER_TO` is set,
`transfer_to_human` are offered by the runtime itself, not declared here.

## Endpoints

| Endpoint | Description |
|----------|-------------|
| `POST /` | Voice API v2 call lifecycle -- `call.incoming` answers and dials the `/stream` leg |
| `WEBSOCKET /stream` | Audio leg bridged to the caller and to the Grok Realtime session |
| `GET /conversations` | Last 20 saved call transcripts, newest first. Guarded by `[Authorize]` -- Basic Auth against the project's access key pair or `ADMIN_USER`/`ADMIN_PASSWORD`; the runtime fails closed with neither configured |
| `GET /dashboard` | Call dashboard -- latency, dead air, and outcome for the last 20 saved calls. Same `[Authorize]` guard as `/conversations` |

## Configuration

| Variable | Description |
|----------|-------------|
| `VOICE_SERVICE_ID` | Voice API v2 service that routes inbound calls to this function |
| `TRANSFER_TO` | Phone number the agent transfers to when the caller asks for a person, in E.164. Leave empty to disable transfers |
| `MAX_CALL_DURATION` | Optional. Longest a call can last, in seconds. Defaults to 1800 (30 minutes) |
| `XAI_API_KEY` (secret) | xAI API key with Realtime API access |

## Files

- **`Function.cs`**: The controller -- `OnIncoming` connects the agent, `GET /conversations` reads saved transcripts back from storage, `GET /dashboard` serves the call dashboard
- **`Init.cs`**: Registers `RestaurantAgent` on Grok
- **`RestaurantAgent.cs`**: The prompt, greeting, tools, and `OnEndAsync`

## Setup

1. Get an xAI API key with Realtime API access -- see the [xAI voice agent guide](https://docs.x.ai/docs/guides/voice/agent)
2. Run `sinch functions init realtime-grok --name my-agent` and pick a Voice v2 service when prompted
3. Set your `XAI_API_KEY` when prompted
4. Edit the prompt and greeting in `RestaurantAgent.cs` to fit your business
5. Set local admin credentials for `[Authorize]`: `dotnet user-secrets set "ADMIN_USER" "admin"` and `dotnet user-secrets set "ADMIN_PASSWORD" "local-dev-password"`
6. Run `dotnet run` to start locally
7. Run `sinch functions deploy` -- it points the service's webhook at the deployed function
