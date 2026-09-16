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
| [Grok Voice Agent (xAI)](node/grok-voice/) | Answer inbound calls with an xAI Grok speech-to-speech voice agent, bridged over SIP | `sinch functions init node/grok-voice` |
| [Inbound Call Bridge](node/inbound-call-bridge/) | Answer an inbound PSTN call, bridge it to an agent, and fall back to a second number when the agent never answers, on Sinch Voice API v2 | `sinch functions init node/inbound-call-bridge` |
| [Number Masking](node/number-masking/) | Anonymous communication between two parties through a Sinch number with session management, on Voice API v2 | `sinch functions init node/number-masking` |
| [Platform Features Showcase](node/platform-features/) | Demonstrates cache, persistent storage, and SQLite database in a practical note-taking API. | `sinch functions init node/platform-features` |
| [RCS AI Chatbot (OpenAI)](node/rcs-openai-chatbot/) | Send RCS appointment reminders and reply to inbound messages with an AI chatbot. Includes a dashboard (public/index.html), private data (assets/contacts.csv), and OpenAI conversation memory. | `sinch functions init node/rcs-openai-chatbot` |
| [Realtime Voice: Deepgram Agent](node/realtime-deepgram/) | A voice agent using Deepgram's Voice Agent API. Single WebSocket orchestrates Nova STT, an LLM of your choice, and Aura TTS. | `sinch functions init node/realtime-deepgram` |
| [Realtime Voice: Google Gemini](node/realtime-google/) | A voice agent using Google's Gemini Live API for native audio-in/audio-out with tool calling. No separate STT or TTS needed. | `sinch functions init node/realtime-google` |
| [Realtime Voice: OpenAI](node/realtime-openai/) | A voice agent using OpenAI's Realtime API for native audio-in/audio-out with tool calling. No separate STT or TTS needed. | `sinch functions init node/realtime-openai` |
| [Simple Voice IVR](node/simple-voice-ivr/) | A basic Yes/No interactive voice response system on Sinch Voice API v2 | `sinch functions init node/simple-voice-ivr` |
| [SMS Autoresponder](node/sms-autoresponder/) | Automatically reply to inbound SMS messages. Includes a web dashboard to set your auto-reply message. | `sinch functions init node/sms-autoresponder` |
| [Track Call Status](node/track-call-status/) | Log every Voice API v2 call lifecycle event to SQLite and serve it back through a polling API and a live dashboard. | `sinch functions init node/track-call-status` |
| [Voice Relay AI Chatbot](node/voice-relay-agent/) | An AI chatbot answering inbound calls over Sinch Voice Relay — Sinch runs STT/TTS, this function only exchanges text with an LLM (OpenAI, Anthropic, or Gemini) | `sinch functions init node/voice-relay-agent` |
| [Voice Relay Echo](node/voice-relay-echo/) | The no-key way to hear Sinch Voice Relay work — answers a call and echoes back everything you say, with a live transcript dashboard. No LLM, no external keys. | `sinch functions init node/voice-relay-echo` |

### C# (.NET)

| Template | What it does | Create it |
|---|---|---|
| [AI Lead Generation (ElevenLabs)](csharp/11labs-leadgen/) | Make outbound calls using ElevenLabs AI agents for lead generation, appointment reminders, and surveys | `sinch functions init csharp/11labs-leadgen` |
| [AI Customer Support (ElevenLabs)](csharp/11labs-support/) | Connect inbound calls to ElevenLabs AI agents for customer support, routing, and information services | `sinch functions init csharp/11labs-support` |
| [Grok Voice Agent (xAI)](csharp/grok-voice/) | Answer inbound calls with an xAI Grok speech-to-speech voice agent, bridged over SIP | `sinch functions init csharp/grok-voice` |
| [Inbound Call Bridge](csharp/inbound-call-bridge/) | Answer an inbound PSTN call, bridge it to an agent, and fall back to a second number when the agent never answers, on Sinch Voice API v2 | `sinch functions init csharp/inbound-call-bridge` |
| [Messenger AI Chatbot (OpenAI)](csharp/messenger-openai-chatbot/) | AI-powered chatbot for Facebook Messenger using Sinch Conversation API and OpenAI Responses API with conversation memory | `sinch functions init csharp/messenger-openai-chatbot` |
| [Number Masking](csharp/number-masking/) | Anonymous communication between two parties through a Sinch number with session management and call routing | `sinch functions init csharp/number-masking` |
| [Simple Voice IVR](csharp/simple-voice-ivr/) | A basic Yes/No interactive voice response system using Sinch Voice API with DTMF input handling | `sinch functions init csharp/simple-voice-ivr` |
| [SMS Autoresponder](csharp/sms-autoresponder/) | Automatically reply to inbound SMS messages. Includes a web dashboard to set your auto-reply message. | `sinch functions init csharp/sms-autoresponder` |
| [Track Call Status](csharp/track-call-status/) | Log every Voice API v2 call lifecycle event to SQLite and serve it back through a polling API and a live dashboard. | `sinch functions init csharp/track-call-status` |
| [Voice Relay AI Chatbot](csharp/voice-relay-agent/) | An AI chatbot answering inbound calls over Sinch Voice Relay — Sinch runs STT/TTS, this function only exchanges text with an LLM (OpenAI, Anthropic, or Gemini) | `sinch functions init csharp/voice-relay-agent` |
| [Voice Relay Echo](csharp/voice-relay-echo/) | The no-key way to hear Sinch Voice Relay work — answers a call and echoes back everything you say, with a live transcript dashboard. No LLM, no external keys. | `sinch functions init csharp/voice-relay-echo` |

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
