/**
 * Voice Relay AI Chatbot on Voice API v2.
 *
 * Port of the developers.sinch.com Voice v2 tutorial "Connect an AI Chatbot (Voice Relay)"
 * (Python + LangChain) onto the Sinch Functions platform. Voice Relay is the trade opposite of
 * a STREAM leg: Sinch runs speech-to-text and text-to-speech, and this function only ever
 * exchanges plain text over the relay WebSocket — no audio, no LangChain, no provider SDKs.
 *
 * `voiceWebhook` answers the caller, joins a bridge, and dials this function's own `/relay`
 * WebSocket as a VOICE_RELAY leg into the same bridge. `/relay` speaks the relay text protocol
 * directly: reply `answer` on `connect`, forward each `text`/`prompt` turn to the configured
 * LLM, and speak the reply back with a plain `fetch` call per provider.
 *
 * The on-the-wire relay protocol (`connect`/`answer`/`text`/`prompt`/`interrupt`/`dtmf`/
 * `textPlaybackStart|Stop|Cancel`) is not part of the Voice v2 OpenAPI/SVAML contract — only the
 * `VOICE_RELAY` destination shape (`endpoint`, `ttsVoice`, `sttLanguage`, `enableInterruptions`,
 * `callHeaders`) is. The message names here match the platform's shipped behavior; if a field
 * ever drifts, the symptom is a silent or one-sided call.
 */
import type { FunctionContext, SinchRuntime, VoiceFunction, WebhookRequest } from '@sinch/functions-runtime';
import { commands, createUniversalConfig, onCall } from '@sinch/functions-runtime';
import { dialRelay } from '@sinch/functions-runtime/voice/v2';
import type { WebSocket as WsWebSocket } from 'ws';

/** Bridge the caller and the relay leg meet in. */
const BRIDGE = 'main';
/** Name given to the inbound leg, so the call-level `onHangup` can end the relay leg. */
const CALLER_LEG = 'caller';
/** Name given to the VOICE_RELAY leg this function answers on. */
const RELAY_LEG = 'relay';

let savedContext: FunctionContext | null = null;

/**
 * Resolve this function's own `/relay` WebSocket address.
 *
 * `dialRelay` takes a full `wss://` URL — it does not resolve a bare path itself, unlike
 * `context.voice.callWithRelay`, which only fits an *outbound* call. `RELAY_URL` overrides this
 * for local development (point it at a tunnel); a deployed function derives it from
 * `FUNCTION_NAME` and `API_URL`, so nothing needs setting after deploy.
 */
function resolveRelayUrl(): string {
  const override = process.env['RELAY_URL'];
  if (override) return override;
  const fnName = process.env['FUNCTION_NAME'];
  const apiUrl = process.env['API_URL'];
  if (!fnName || !apiUrl) return '';
  if (!/^[a-z0-9][a-z0-9-]{0,51}$/.test(fnName)) return '';
  const match = apiUrl.match(/api\.functions\.(\w+)\.sinchvoice\.org/);
  if (!match) return '';
  return `wss://${fnName}.fn-${match[1]}.sinch.com/relay`;
}

// ─── Relay protocol messages ────────────────────────────────────────────────

interface RelayMessage {
  command: string;
  text?: string;
  isLast?: boolean;
  isInterruptible?: boolean;
  callId?: string;
  serviceId?: string;
  digits?: string;
  [key: string]: unknown;
}

/** One conversation turn, kept per-connection and discarded when the call ends. */
interface Turn {
  role: 'user' | 'assistant';
  content: string;
}

const DEFAULT_MODELS: Record<string, string> = {
  openai: 'gpt-4o-mini',
  anthropic: 'claude-haiku-4-5',
  gemini: 'gemini-2.0-flash',
};

/** Call one LLM provider with a plain `fetch` — no SDKs, no LangChain. */
async function callLlm(
  provider: string,
  apiKey: string,
  model: string,
  systemPrompt: string,
  history: Turn[]
): Promise<string> {
  if (provider === 'anthropic') {
    const res = await fetch('https://api.anthropic.com/v1/messages', {
      method: 'POST',
      headers: {
        'content-type': 'application/json',
        'x-api-key': apiKey,
        'anthropic-version': '2023-06-01',
      },
      body: JSON.stringify({
        model,
        max_tokens: 1024,
        system: systemPrompt,
        messages: history.map((t) => ({ role: t.role, content: t.content })),
      }),
    });
    if (!res.ok) throw new Error(`Anthropic API error ${res.status}: ${await res.text()}`);
    const data = (await res.json()) as { content?: { type: string; text?: string }[] };
    return data.content?.find((b) => b.type === 'text')?.text ?? '';
  }

  if (provider === 'gemini') {
    const res = await fetch(
      `https://generativelanguage.googleapis.com/v1beta/models/${model}:generateContent?key=${apiKey}`,
      {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({
          systemInstruction: { parts: [{ text: systemPrompt }] },
          contents: history.map((t) => ({
            role: t.role === 'assistant' ? 'model' : 'user',
            parts: [{ text: t.content }],
          })),
        }),
      }
    );
    if (!res.ok) throw new Error(`Gemini API error ${res.status}: ${await res.text()}`);
    const data = (await res.json()) as {
      candidates?: { content?: { parts?: { text?: string }[] } }[];
    };
    return data.candidates?.[0]?.content?.parts?.[0]?.text ?? '';
  }

  // Default: OpenAI-compatible chat completions.
  const res = await fetch('https://api.openai.com/v1/chat/completions', {
    method: 'POST',
    headers: {
      'content-type': 'application/json',
      authorization: `Bearer ${apiKey}`,
    },
    body: JSON.stringify({
      model,
      messages: [
        { role: 'system', content: systemPrompt },
        ...history.map((t) => ({ role: t.role, content: t.content })),
      ],
    }),
  });
  if (!res.ok) throw new Error(`OpenAI API error ${res.status}: ${await res.text()}`);
  const data = (await res.json()) as { choices?: { message?: { content?: string } }[] };
  return data.choices?.[0]?.message?.content ?? '';
}

function send(ws: WsWebSocket, message: RelayMessage): void {
  ws.send(JSON.stringify(message));
}

function sayText(ws: WsWebSocket, text: string): void {
  send(ws, { command: 'text', text, isLast: true, isInterruptible: true });
}

/**
 * `/relay` WebSocket handler — the Voice Relay leg dialled from `voiceWebhook`.
 *
 * History lives only on this connection's closure; it is discarded the moment the socket
 * closes, matching the tutorial's "history is per-connection and in memory".
 */
async function handleRelay(ws: WsWebSocket): Promise<void> {
  const history: Turn[] = [];

  if (!savedContext) {
    console.error('[voice-relay-agent] No context — call.incoming not seen yet?');
    ws.close(1011, 'No context');
    return;
  }
  const config = createUniversalConfig(savedContext);
  const companyName = config.getVariable('COMPANY_NAME', 'Your Company');
  const greeting = config.getVariable('GREETING', `Hello! Thanks for calling ${companyName}.`);
  const provider = (config.getVariable('LLM_PROVIDER', 'openai') ?? 'openai').toLowerCase();
  const apiKey = config.getSecret('LLM_API_KEY');
  const model = config.getVariable('LLM_MODEL', DEFAULT_MODELS[provider] ?? DEFAULT_MODELS['openai']);

  let systemPrompt = `You are a helpful receptionist for ${companyName}. Keep replies short and conversational.`;
  try {
    const text = await savedContext.assets('system_prompt.md');
    systemPrompt = text.replace(/\{\{COMPANY_NAME\}\}/g, companyName ?? 'Your Company');
  } catch {
    // Ship the fallback persona above rather than fail the call over a missing asset.
  }

  ws.on('message', (raw: Buffer | string) => {
    void (async () => {
      let msg: RelayMessage;
      try {
        msg = JSON.parse(String(raw)) as RelayMessage;
      } catch {
        console.error('[voice-relay-agent] Non-JSON relay message, ignoring');
        return;
      }

      switch (msg.command) {
        case 'connect':
          send(ws, { command: 'answer' });
          sayText(ws, greeting ?? 'Hello!');
          history.push({ role: 'assistant', content: greeting ?? 'Hello!' });
          break;

        case 'text':
        case 'prompt': {
          const userText = msg.text ?? '';
          if (!userText) break;
          history.push({ role: 'user', content: userText });
          try {
            if (!apiKey) throw new Error('LLM_API_KEY is not configured');
            const reply = await callLlm(provider, apiKey, model ?? DEFAULT_MODELS['openai']!, systemPrompt, history);
            const text = reply || "Sorry, I didn't catch that — could you say it again?";
            history.push({ role: 'assistant', content: text });
            sayText(ws, text);
          } catch (err) {
            console.error('[voice-relay-agent] LLM error:', err);
            sayText(ws, "Sorry, I'm having trouble right now. Could you say that again?");
          }
          break;
        }

        case 'interrupt':
          console.info('[voice-relay-agent] interrupt (barge-in)');
          break;

        case 'dtmf':
          console.info('[voice-relay-agent] dtmf:', msg.digits);
          break;

        case 'textPlaybackStart':
        case 'textPlaybackStop':
        case 'textPlaybackCancel':
          console.info(`[voice-relay-agent] ${msg.command}`);
          break;

        default:
          console.info('[voice-relay-agent] unhandled relay command:', msg.command);
      }
    })();
  });

  ws.on('close', () => {
    console.info('[voice-relay-agent] relay socket closed, history discarded');
  });

  ws.on('error', (err) => console.error('[voice-relay-agent] relay socket error:', err));
}

// ─── Exported function handlers ────────────────────────────────────────────

export default {
  setup(runtime: SinchRuntime) {
    runtime.onWebSocket('/relay', (ws) => void handleRelay(ws));
  },

  voiceWebhook(context: FunctionContext, event: WebhookRequest) {
    return onCall({
      // Answer the caller into a bridge, then dial this function's own Voice Relay socket into
      // the same bridge. The call-level `onHangup` is what keeps the relay leg from being left
      // dangling when the caller hangs up — naming `onAnswer` on the dial detaches it from the
      // service webhook for every other outcome, so busy/failure default to a bare hangup rather
      // than silence (see `commands.ts` `buildDial`).
      incoming: async () => {
        savedContext = context;
        const config = createUniversalConfig(context);
        const relayUrl = process.env['RELAY_URL'] || resolveRelayUrl();
        if (!relayUrl) throw new Error('Cannot determine relay URL — set RELAY_URL env var');

        const relay = dialRelay(relayUrl, {
          ttsVoice: config.getVariable('TTS_VOICE', 'Emma') ?? 'Emma',
          sttLanguage: config.getVariable('STT_LANGUAGE', 'en-US') ?? 'en-US',
          enableInterruptions: true,
        });

        return {
          callName: CALLER_LEG,
          commands: commands()
            .answer()
            .bridgeCall(BRIDGE)
            .dial(relay, {
              callName: RELAY_LEG,
              onAnswer: (c) => c.bridgeCall(BRIDGE),
            })
            .build(),
          onHangup: commands().hangup(RELAY_LEG).build(),
        };
      },

      completed: (e) => {
        console.info(`[voice-relay-agent] ${e.event} — callId ${String(e.call['callId'] ?? '')}`);
      },
    })(context, event);
  },
} satisfies VoiceFunction;
