/**
 * Voice Relay Echo — the no-key way to hear Sinch Voice Relay work.
 *
 * Zero dependencies, zero external API keys. On `call.incoming` it answers, bridges the caller,
 * and dials this function's own `/relay` endpoint as a VOICE_RELAY leg — exactly the wiring
 * `voice-relay-agent` uses. When the relay leg connects it plays GREETING; every caller
 * utterance Sinch transcribes as `text`/`prompt` is echoed straight back as
 * "<ECHO_PREFIX> <what you said>". No LLM, no provider SDK, nothing to configure beyond the
 * voice service.
 *
 * The on-the-wire relay protocol (`connect`/`answer`/`text`/`prompt`/`interrupt`/`dtmf`/
 * `textPlaybackStart|Stop|Cancel`) is not part of the Voice v2 OpenAPI/SVAML contract — only the
 * `VOICE_RELAY` destination shape (`endpoint`, `ttsVoice`, `sttLanguage`, `enableInterruptions`,
 * `callHeaders`) is. See voice-relay-agent's README for the same caveat.
 */
import type {
  FunctionContext,
  FunctionRequest,
  FunctionResponse,
  SinchRuntime,
  VoiceFunction,
  WebhookRequest,
} from '@sinch/functions-runtime';
import { commands, createUniversalConfig, onCall } from '@sinch/functions-runtime';
import { dialRelay } from '@sinch/functions-runtime/voice/v2';
import type { WebSocket as WsWebSocket } from 'ws';

/** Bridge the caller and the relay leg meet in. */
const BRIDGE = 'main';
/** Name given to the inbound leg, so the call-level `onHangup` can end the relay leg. */
const CALLER_LEG = 'caller';
/** Name given to the VOICE_RELAY leg this function answers on. */
const RELAY_LEG = 'relay';

/** Transcript lines kept per call, oldest dropped first. */
const MAX_LINES_PER_CALL = 50;
/** Calls tracked in memory at once, oldest dropped first — this is a demo, not a store. */
const MAX_TRACKED_CALLS = 20;

let savedContext: FunctionContext | null = null;

/**
 * Resolve this function's own `/relay` WebSocket address. Copied from `voice-relay-agent`
 * verbatim — see that template for the derivation rationale.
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

/** One transcript line, kept per call and dropped once a call is evicted. */
interface TranscriptLine {
  timestamp: string;
  direction: 'caller' | 'function';
  text: string;
  /**
   * Milliseconds from the caller's `text`/`prompt` message arriving to this reply being sent.
   * Only set on `function`-direction lines that are a direct echo of a caller turn. The relay
   * protocol carries no timestamp of its own on `text`/`prompt` messages, so there is no second
   * "wire latency" number to report here — only the time this function spent replying.
   */
  latencyMs?: number;
}

/** Transcript lines by callId, insertion order oldest-call-first. */
const transcripts = new Map<string, TranscriptLine[]>();

function recordLine(callId: string, line: TranscriptLine): void {
  if (!transcripts.has(callId)) {
    if (transcripts.size >= MAX_TRACKED_CALLS) {
      const oldest = transcripts.keys().next().value;
      if (oldest !== undefined) transcripts.delete(oldest);
    }
    transcripts.set(callId, []);
  }
  const lines = transcripts.get(callId)!;
  lines.push(line);
  if (lines.length > MAX_LINES_PER_CALL) lines.shift();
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
 * Same message handling as `voice-relay-agent`'s `/relay`, minus the LLM call: every caller
 * turn is echoed back with `ECHO_PREFIX` prepended.
 */
async function handleRelay(ws: WsWebSocket): Promise<void> {
  // The relay protocol has no reliable callId on `connect` in every deployment, so fall back to
  // a locally-minted id — good enough for a demo transcript, not for correlating with call
  // records elsewhere.
  let callId = `call-${Date.now()}`;

  if (!savedContext) {
    console.error('[voice-relay-echo] No context — call.incoming not seen yet?');
    ws.close(1011, 'No context');
    return;
  }
  const config = createUniversalConfig(savedContext);
  const companyName = config.getVariable('COMPANY_NAME', 'Your Company');
  const greeting = config.getVariable('GREETING', `Hello! Thanks for calling ${companyName}.`);
  const echoPrefix = config.getVariable('ECHO_PREFIX', 'You said:');

  ws.on('message', (raw: Buffer | string) => {
    let msg: RelayMessage;
    try {
      msg = JSON.parse(String(raw)) as RelayMessage;
    } catch {
      console.error('[voice-relay-echo] Non-JSON relay message, ignoring');
      return;
    }

    if (typeof msg.callId === 'string' && msg.callId) callId = msg.callId;

    switch (msg.command) {
      case 'connect': {
        send(ws, { command: 'answer' });
        const text = greeting ?? 'Hello!';
        sayText(ws, text);
        recordLine(callId, { timestamp: new Date().toISOString(), direction: 'function', text });
        break;
      }

      case 'text':
      case 'prompt': {
        const receivedAt = Date.now();
        const userText = msg.text ?? '';
        if (!userText) break;
        recordLine(callId, {
          timestamp: new Date(receivedAt).toISOString(),
          direction: 'caller',
          text: userText,
        });

        const reply = `${echoPrefix ?? 'You said:'} ${userText}`;
        sayText(ws, reply);
        recordLine(callId, {
          timestamp: new Date().toISOString(),
          direction: 'function',
          text: reply,
          latencyMs: Date.now() - receivedAt,
        });
        break;
      }

      case 'interrupt':
        console.info('[voice-relay-echo] interrupt (barge-in)');
        break;

      case 'dtmf':
        console.info('[voice-relay-echo] dtmf:', msg.digits);
        break;

      case 'textPlaybackStart':
      case 'textPlaybackStop':
      case 'textPlaybackCancel':
        console.info(`[voice-relay-echo] ${msg.command}`);
        break;

      default:
        console.info('[voice-relay-echo] unhandled relay command:', msg.command);
    }
  });

  ws.on('close', () => {
    console.info(`[voice-relay-echo] relay socket closed for call ${callId}`);
  });

  ws.on('error', (err) => console.error('[voice-relay-echo] relay socket error:', err));
}

// ─── Exported function handlers ────────────────────────────────────────────

export default {
  setup(runtime: SinchRuntime) {
    runtime.onWebSocket('/relay', (ws) => void handleRelay(ws));
  },

  voiceWebhook(context: FunctionContext, event: WebhookRequest) {
    return onCall({
      // Answer the caller into a bridge, then dial this function's own Voice Relay socket into
      // the same bridge. See voice-relay-agent's identical wiring for why onAnswer must be named
      // whenever any dial event is, and why onHangup targets the relay leg.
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
        console.info(`[voice-relay-echo] ${e.event} — callId ${String(e.call['callId'] ?? '')}`);
      },
    })(context, event);
  },

  /** GET /transcript — transcript lines grouped by call, newest call first. */
  async transcript(_context: FunctionContext, _request: FunctionRequest): Promise<FunctionResponse> {
    const calls = [...transcripts.entries()].reverse().map(([callId, lines]) => {
      const latencies = lines.map((l) => l.latencyMs).filter((v): v is number => v != null);
      const avgLatencyMs = latencies.length
        ? Math.round(latencies.reduce((a, b) => a + b, 0) / latencies.length)
        : null;
      return { callId, avgLatencyMs, lines };
    });
    return { statusCode: 200, body: { calls } };
  },
} satisfies VoiceFunction;
