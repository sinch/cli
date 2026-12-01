# Sinch Functions templates

Ready-to-run examples for [Sinch Functions](https://developers.sinch.com/docs/functions): serverless
Node.js/TypeScript and C# functions that answer phone calls, reply to SMS, run RCS and WhatsApp
chatbots, and connect callers to AI voice agents on the Sinch network.

Every folder here is a complete, runnable project: it is exactly what `sinch functions init`
creates, with the shared base files (`package.json`, `tsconfig.json`, `runtime.json`, agent
instructions) already merged in. Browse the code, copy what you need, or create your own copy
with the CLI command in the table.

## Templates

<!-- templates:start -->
### Node.js (TypeScript)

| Template | What it does | Create it |
|---|---|---|
| [Inbound Call Bridge](node/inbound-call-bridge/) | Answer a call, ring your agent, and try a second number if nobody picks up. | `sinch functions init node/inbound-call-bridge` |
| [Number Masking](node/number-masking/) | Connect two callers through your number without either seeing the other's. | `sinch functions init node/number-masking` |
| [Platform Features Demo](node/platform-features/) | Store a note in cache, storage, and SQLite at once, so you can see all three land. | `sinch functions init node/platform-features` |
| [RCS Echo](node/rcs-echo/) | Message your RCS test sender and get your own text echoed back, as a first two-way conversation. | `sinch functions init node/rcs-echo` |
| [RCS AI Chatbot (OpenAI)](node/rcs-openai-chatbot/) | Send RCS appointment reminders and reply to messages with an OpenAI assistant. | `sinch functions init node/rcs-openai-chatbot` |
| [Realtime Voice: Deepgram Agent](node/realtime-deepgram/) | Talk to a Deepgram voice agent over one WebSocket, no separate STT or TTS to wire up. | `sinch functions init node/realtime-deepgram` |
| [Realtime Voice: ElevenLabs](node/realtime-elevenlabs/) | Talk to an ElevenLabs conversational voice agent, with your own agent configuration and tool calling built in. | `sinch functions init node/realtime-elevenlabs` |
| [Realtime Voice: Google Gemini](node/realtime-google/) | Talk to a Gemini Live voice agent with native audio and tool calling built in. | `sinch functions init node/realtime-google` |
| [Realtime Voice: Grok](node/realtime-grok/) | Talk to an xAI Grok voice agent with native speech-to-speech audio and tool calling built in. | `sinch functions init node/realtime-grok` |
| [Realtime Voice: OpenAI](node/realtime-openai/) | Talk to an OpenAI GPT-Live voice agent with native audio and tool calling built in. | `sinch functions init node/realtime-openai` |
| [Simple Voice IVR](node/simple-voice-ivr/) | Play a press-1-or-2 menu and say something different for each answer. | `sinch functions init node/simple-voice-ivr` |
| [SMS/RCS Autoresponder](node/sms-autoresponder/) | Text or RCS-message your number and get back the auto-reply you set from the built-in dashboard. | `sinch functions init node/sms-autoresponder` |
| [Track Call Status](node/track-call-status/) | Log every call event to SQLite and watch them arrive on a live dashboard. | `sinch functions init node/track-call-status` |
| [Voice Relay AI Chatbot](node/voice-relay-agent/) | Answer calls and let the caller talk to an LLM in real time over Sinch Voice Relay. | `sinch functions init node/voice-relay-agent` |
| [Voice Relay Echo](node/voice-relay-echo/) | Call in, say something, and hear it echoed back with a live transcript dashboard. | `sinch functions init node/voice-relay-echo` |

### C# (.NET)

| Template | What it does | Create it |
|---|---|---|
| [AI Lead Generation (ElevenLabs)](csharp/11labs-leadgen/) | Place an outbound call and hand it to an ElevenLabs AI agent for the whole conversation. | `sinch functions init csharp/11labs-leadgen` |
| [AI Customer Support (ElevenLabs)](csharp/11labs-support/) | Answer inbound calls with a menu, then hand the caller to an ElevenLabs AI agent. | `sinch functions init csharp/11labs-support` |
| [Inbound Call Bridge](csharp/inbound-call-bridge/) | Answer a call, ring your agent, and try a second number if nobody picks up. | `sinch functions init csharp/inbound-call-bridge` |
| [Messenger AI Chatbot (OpenAI)](csharp/messenger-openai-chatbot/) | Reply to Messenger, WhatsApp, or SMS messages with an OpenAI assistant that remembers the conversation. | `sinch functions init csharp/messenger-openai-chatbot` |
| [Number Masking](csharp/number-masking/) | Connect two callers through your number without either seeing the other's. | `sinch functions init csharp/number-masking` |
| [Platform Features Demo](csharp/platform-features/) | Store a note in cache, storage, and SQLite at once, so you can see all three land. | `sinch functions init csharp/platform-features` |
| [RCS AI Chatbot (OpenAI)](csharp/rcs-openai-chatbot/) | Send RCS appointment reminders and reply to messages with an OpenAI assistant. | `sinch functions init csharp/rcs-openai-chatbot` |
| [Realtime Voice: Deepgram Agent](csharp/realtime-deepgram/) | Talk to a Deepgram voice agent over one WebSocket, no separate STT or TTS to wire up. | `sinch functions init csharp/realtime-deepgram` |
| [Realtime Voice: Google Gemini](csharp/realtime-google/) | Talk to a Gemini Live voice agent with native audio and tool calling built in. | `sinch functions init csharp/realtime-google` |
| [Realtime Voice: Grok](csharp/realtime-grok/) | Talk to an xAI Grok voice agent with native speech-to-speech audio and tool calling built in. | `sinch functions init csharp/realtime-grok` |
| [Realtime Voice: OpenAI](csharp/realtime-openai/) | Talk to an OpenAI GPT-Live voice agent with native audio and tool calling built in. | `sinch functions init csharp/realtime-openai` |
| [Simple Voice IVR](csharp/simple-voice-ivr/) | Play a press-1-or-2 menu and say something different for each answer. | `sinch functions init csharp/simple-voice-ivr` |
| [SMS/RCS Autoresponder](csharp/sms-autoresponder/) | Text or RCS-message your number and get back the auto-reply you set from the built-in dashboard. | `sinch functions init csharp/sms-autoresponder` |
| [Track Call Status](csharp/track-call-status/) | Log every call event to SQLite and watch them arrive on a live dashboard. | `sinch functions init csharp/track-call-status` |
| [Voice Relay AI Chatbot](csharp/voice-relay-agent/) | Answer calls and let the caller talk to an LLM in real time over Sinch Voice Relay. | `sinch functions init csharp/voice-relay-agent` |
| [Voice Relay Echo](csharp/voice-relay-echo/) | Call in, say something, and hear it echoed back with a live transcript dashboard. | `sinch functions init csharp/voice-relay-echo` |

<!-- templates:end -->

## What is Sinch Functions?

Sinch Functions runs your code on Sinch infrastructure, next to the Voice, SMS and Conversation
APIs. You write a handler, Sinch hosts it, gives it a public URL, and points your Sinch number or
Conversation app at it. Cache, key-value storage, a SQLite database and a local tunnel for webhook
testing are built in, so an SMS autoresponder or a voice IVR is one file of code, not a stack.

## Run a template

You need [Node.js 24+](https://nodejs.org) (or the [.NET 10 SDK](https://dotnet.microsoft.com/download)
for the C# templates) and a [Sinch account](https://dashboard.sinch.com).

```bash
npm install -g @sinch/cli
sinch auth login
sinch functions init node/sms-autoresponder   # any "Create it" command from the table
cd sms-autoresponder
sinch functions dev --tunnel                  # runs locally, with a public tunnel URL for webhooks
sinch functions deploy                        # deploys to Sinch and prints the function URL
```

`sinch functions init` downloads the same code you see here and adds what a project needs to
run: `sinch.json` (function metadata) plus your project ID, API key and the template's variables,
written to `.env` for Node.js templates and `appsettings.json` for C# ones. Cloning this
repository on its own is enough to read and reuse the code, but not to run it: use `init` for that.

Each template's own README explains what it does, which Sinch products it needs, and how to
configure them.

## About this folder

`templates/` is generated. It is published by the build that ships templates to the Sinch
Functions catalog, so what you see here is what `sinch functions init` installs, at the same
version. Pull requests against this folder are overwritten on the next publish; please open an
[issue](https://github.com/sinch/cli/issues) instead and we will fix it at the source. The rest of
this repository is maintained by hand and takes PRs on the usual terms.

- Documentation: https://developers.sinch.com/docs/functions
- CLI: https://www.npmjs.com/package/@sinch/cli
- Node.js runtime: https://www.npmjs.com/package/@sinch/functions-runtime
