# Voice Relay AI Chatbot

A voice agent running over Sinch Voice Relay: Sinch does the speech-to-text and text-to-speech,
and the realtime agent drives the LLM as a text loop on top of that connection.

## How it works

`RestaurantAgent` registers with `AddRealtimeAgent<RestaurantAgent>` in `Init.cs`, wired to
`UseVoiceRelay()`. `FunctionController.OnIncoming` returns `agent.Connect(call, builder)`, which builds
the whole call plan: it answers the caller and dials the Voice Relay leg, reusing its socket,
token handshake, tool dispatch, and barge-in -- `RestaurantAgent.cs` only supplies the business
logic: the prompt, the tools, and what happens when the call ends. With `UseVoiceRelay`, `Model` names
any model served by an OpenAI Responses-compatible endpoint (OpenAI itself, Azure OpenAI, or a
gateway such as OpenRouter or LiteLLM, via `OPENAI_BASE_URL`). The prompt and greeting are plain
strings in `RestaurantAgent.cs`. Calls end after 30 minutes unless `MAX_CALL_DURATION` is set.

## Tools

`check_availability` and `book_table` are `[AgentTool]` methods on `RestaurantAgent` -- edit them,
or add more, to fit your business. `hangup_call` and, when `TRANSFER_TO` is set,
`transfer_to_human` are offered by the runtime itself, not declared here.

## Endpoints

| Endpoint | Description |
|----------|-------------|
| `POST /` | Voice API v2 call lifecycle -- `call.incoming` answers and dials the Voice Relay leg |
| `WEBSOCKET /relay` | Voice Relay text protocol, owned by the runtime's realtime agent relay adapter |
| `GET /conversations` | Last 20 saved call transcripts, newest first. Guarded by `[Authorize]` -- Basic Auth against the project's access key pair or `ADMIN_USER`/`ADMIN_PASSWORD`; the runtime fails closed with neither configured |
| `GET /dashboard` | Call dashboard -- latency, dead air, and outcome for the last 20 saved calls. Same `[Authorize]` guard as `/conversations` |

## Configuration

| Variable | Description |
|----------|-------------|
| `VOICE_SERVICE_ID` | Voice API v2 service that routes inbound calls to this function |
| `TRANSFER_TO` | Phone number the agent transfers to when the caller asks for a person, in E.164. Leave empty to disable transfers |
| `MAX_CALL_DURATION` | Optional. Longest a call can last, in seconds. Defaults to 1800 (30 minutes) |
| `OPENAI_BASE_URL` | Base URL of an OpenAI-compatible Responses API (for example Azure OpenAI, OpenRouter or LiteLLM). Leave empty to use OpenAI |
| `OPENAI_API_KEY` (secret) | API key for OpenAI, used for the Responses API text loop |

## Files

- **`Function.cs`**: The controller -- `OnIncoming` connects the agent, `GET /conversations` reads saved transcripts back from storage, `GET /dashboard` serves the call dashboard
- **`Init.cs`**: Registers `RestaurantAgent` on Voice Relay, model `gpt-5.4-nano`
- **`RestaurantAgent.cs`**: The prompt, greeting, tools, and `OnEndAsync`

## Setup

1. Get an OpenAI API key at [platform.openai.com](https://platform.openai.com)
2. Run `sinch functions init voice-relay-agent --name my-agent` and pick a Voice v2 service when prompted
3. Set your `OPENAI_API_KEY` when prompted
4. Edit the prompt and greeting in `RestaurantAgent.cs` to fit your business
5. Set local admin credentials for `[Authorize]`: `dotnet user-secrets set "ADMIN_USER" "admin"` and `dotnet user-secrets set "ADMIN_PASSWORD" "local-dev-password"`
6. Run `dotnet run` to start locally
7. Run `sinch functions deploy` -- it points the service's webhook at the deployed function
