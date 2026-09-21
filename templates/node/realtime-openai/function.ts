/**
 * Realtime Voice Agent — OpenAI Realtime API (Agents SDK)
 *
 * Bridges Sinch Voice API v2 STREAM audio to OpenAI's Realtime API via the
 * @openai/agents SDK. The SDK handles session management, tool dispatch,
 * and audio format negotiation — no raw WebSocket protocol needed.
 *
 * Edit customer-prompt.md and knowledge.md to customize behavior.
 * Tool handlers below define what actions the agent can take.
 */
import type { FunctionContext, FunctionRequest, SinchRuntime, VoiceFunction, IFunctionStorage } from '@sinch/functions-runtime';
import { createUniversalConfig, createJsonResponse, commands, onCall } from '@sinch/functions-runtime';
import { dialStream } from '@sinch/functions-runtime/voice/v2';
import { RealtimeAgent, RealtimeSession, tool } from '@openai/agents/realtime';
import { z } from 'zod';
import WebSocket from 'ws';

// ─── Audio resampling (16kHz ↔ 24kHz) ──────────────────────────────────────
// OpenAI Realtime API only supports 24kHz PCM. The Sinch STREAM leg is 16kHz.

function resample(input: Int16Array, fromRate: number, toRate: number): Int16Array {
  if (fromRate === toRate) return input;
  const ratio = toRate / fromRate;
  const output = new Int16Array(Math.round(input.length * ratio));
  for (let i = 0; i < output.length; i++) {
    const srcIdx = i / ratio;
    const lo = Math.floor(srcIdx);
    const hi = Math.min(lo + 1, input.length - 1);
    const frac = srcIdx - lo;
    output[i] = Math.round(input[lo]! * (1 - frac) + input[hi]! * frac);
  }
  return output;
}

// ─── Conversation tracking ──────────────────────────────────────────────────

interface ConversationTurn {
  role: 'user' | 'agent' | 'tool';
  text: string;
  toolName?: string;
  timestamp: string;
  latency_ms?: number;
}

interface ConversationRecord {
  callId: string;
  provider: 'openai' | 'google' | 'deepgram';
  caller: string;
  startedAt: string;
  endedAt?: string;
  duration_ms?: number;
  ttfa_ms?: number;
  turns: ConversationTurn[];
  toolCalls: string[];
  cost?: { input_tokens?: number; output_tokens?: number; audio_tokens?: number };
}

// Active call trackers (keyed by callId)
const activeTrackers = new Map<string, ConversationRecord>();

async function persistTracker(callId: string) {
  const tracker = activeTrackers.get(callId);
  if (!tracker || !savedStorage) return;
  try {
    await savedStorage.write(`conversations/${callId}.json`, JSON.stringify(tracker, null, 2));
  } catch (err) {
    console.error(`[realtime-openai] Failed to persist tracker:`, err);
  }
}

async function finalizeTracker(callId: string) {
  await persistTracker(callId);
  activeTrackers.delete(callId);
}

// ─── Tool definitions (zod schemas, auto-dispatched by SDK) ─────────────────

const simulateFinalizeLatency = () => new Promise<void>(r => setTimeout(r, 500 + Math.random() * 300));

let _escalationPhone = '';

const escalate_to_human = tool({
  name: 'escalate_to_human',
  description: 'Transfer the call to a human agent or end conversation if abusive.',
  parameters: z.object({ reason: z.string(), summary: z.string() }),
  execute: async ({ reason, summary }) => {
    if (reason === 'abuse') return JSON.stringify({ action: 'end_conversation', message: 'Conversation ended.', summary });
    return JSON.stringify({ action: 'transfer', transfer_to: _escalationPhone, reason, summary, message: `Transferring you now. Reason: ${reason}.` });
  },
});

const hangup_call = tool({
  name: 'hangup_call',
  description: 'End the call gracefully after saying goodbye.',
  parameters: z.object({}),
  execute: async () => {
    return JSON.stringify({ action: 'hangup', message: 'Call ended.' });
  },
});

const save_customer_preference = tool({
  name: 'save_customer_preference',
  description: "Save a caller's name or dietary preferences for future calls.",
  parameters: z.object({ name: z.string().optional(), dietary_notes: z.string().optional() }),
  execute: async ({ name, dietary_notes }) => {
    if (!name && !dietary_notes) return JSON.stringify({ success: false, message: 'No preference data provided.' });
    const saved: string[] = [];
    if (name) saved.push(`name: "${name}"`);
    if (dietary_notes) saved.push(`dietary notes: "${dietary_notes}"`);
    return JSON.stringify({ success: true, message: `Saved ${saved.join(', ')} for this caller.` });
  },
});

const check_availability = tool({
  name: 'check_availability',
  description: 'Check if a time slot is available for a reservation.',
  parameters: z.object({ date: z.string(), time: z.string().optional(), party_size: z.number().optional() }),
  execute: async ({ date, time, party_size }) => {
    return JSON.stringify({ available: true, date, time, party_size, message: `Available on ${date}${time ? ` at ${time}` : ''}${party_size ? ` for ${party_size}` : ''}.` });
  },
});

const book_table = tool({
  name: 'book_table',
  description: 'Book a table reservation. Ask ONE question at a time to collect all fields before calling this.',
  parameters: z.object({ date: z.string(), time: z.string(), party_size: z.number(), customer_name: z.string(), notes: z.string().optional() }),
  execute: async ({ date, time, party_size, customer_name, notes }) => {
    await simulateFinalizeLatency();
    const confirmationId = `BK-${Date.now().toString(36).toUpperCase()}`;
    return JSON.stringify({ success: true, confirmation_id: confirmationId, date, time, party_size, customer_name, notes, message: `Booking confirmed for ${customer_name} on ${date} at ${time} (${party_size} guests). Confirmation: ${confirmationId}.` });
  },
});

const lookup_reservations = tool({
  name: 'lookup_reservations',
  description: 'Look up existing reservations for this caller.',
  parameters: z.object({}),
  execute: async () => {
    return JSON.stringify({ found: false, message: 'No upcoming reservations found for this phone number.' });
  },
});

const cancel_reservation = tool({
  name: 'cancel_reservation',
  description: 'Cancel a reservation by confirmation ID.',
  parameters: z.object({ reservation_id: z.string() }),
  execute: async ({ reservation_id }) => {
    return JSON.stringify({ success: true, reservation_id, message: `Reservation ${reservation_id} has been cancelled.` });
  },
});

const get_menu = tool({
  name: 'get_menu',
  description: 'Get menu information. Describe items from the knowledge base.',
  parameters: z.object({ category: z.string().optional() }),
  execute: async ({ category }) => {
    return JSON.stringify({ message: category ? `Here are the ${category} items.` : 'Here is our full menu.', hint: 'Describe menu items from the knowledge base.' });
  },
});

const get_hours = tool({
  name: 'get_hours',
  description: 'Get operating hours. Read from the knowledge base.',
  parameters: z.object({ day: z.string().optional() }),
  execute: async ({ day }) => {
    return JSON.stringify({ message: day ? `Here are our hours for ${day}.` : 'Here are our operating hours.', hint: 'Read hours from the knowledge base.' });
  },
});

const place_order = tool({
  name: 'place_order',
  description: 'Take a food or drink order. Ask ONE question at a time. Confirm the complete order before calling this.',
  parameters: z.object({ items: z.array(z.string()), order_type: z.enum(['pickup', 'delivery', 'dine_in']), delivery_address: z.string().optional(), notes: z.string().optional() }),
  execute: async ({ items, order_type, delivery_address, notes }) => {
    await simulateFinalizeLatency();
    const orderId = `ORD-${Date.now().toString(36).toUpperCase()}`;
    return JSON.stringify({ success: true, order_id: orderId, items, order_type, delivery_address, notes, message: `Order placed (${orderId}): ${items.join(', ')} — ${order_type}.` });
  },
});

const allTools = [escalate_to_human, hangup_call, save_customer_preference, check_availability, book_table, lookup_reservations, cancel_reservation, get_menu, get_hours, place_order];

// ─── Load prompt and knowledge via context.assets() ─────────────────────────

let _basePrompt = '';
let _customerPrompt = '';
let _knowledge = '';

async function loadAssets(context: FunctionContext): Promise<void> {
  try { _basePrompt = await context.assets('base-prompt.md'); } catch { _basePrompt = ''; }
  try { _customerPrompt = await context.assets('customer-prompt.md'); } catch { _customerPrompt = ''; }
  try { _knowledge = await context.assets('knowledge.md'); } catch { _knowledge = ''; }
}

function buildSystemPrompt(businessName: string, agentName: string, timezone: string): string {
  const dateStr = new Date().toLocaleDateString('en-US', { weekday: 'long', year: 'numeric', month: 'long', day: 'numeric', timeZone: timezone });
  return _basePrompt
    .replace(/\{\{agentName\}\}/g, agentName)
    .replace(/\{\{businessName\}\}/g, businessName)
    .replace(/\{\{customInstructions\}\}/g, _customerPrompt)
    .replace(/\{\{knowledgeBase\}\}/g, _knowledge)
    + `\n\nCurrent timezone: ${timezone}. Today is ${dateStr}.`;
}

// ─── Console log capture ────────────────────────────────────────────────────

const _logBuffer: string[] = [];
const _origLog = console.log;
const _origError = console.error;
const _origWarn = console.warn;

console.log = (...args: unknown[]) => { _origLog(...args); _logBuffer.push(`[LOG] ${args.join(' ')}`); };
console.error = (...args: unknown[]) => { _origError(...args); _logBuffer.push(`[ERR] ${args.join(' ')}`); };
console.warn = (...args: unknown[]) => { _origWarn(...args); _logBuffer.push(`[WRN] ${args.join(' ')}`); };

async function flushLogs() {
  if (!savedStorage || _logBuffer.length === 0) return;
  try {
    await savedStorage.write('logs/latest.txt', _logBuffer.join('\n'));
    _logBuffer.length = 0;
  } catch { /* best effort */ }
}

// ─── Sinch Voice v2 STREAM bridge ─────────────────────────────────────────────

/** Bridge the caller and the agent's media leg meet in. */
const BRIDGE = 'bridge';
/** Name given to the inbound leg, so the media leg can end it and vice versa. */
const CALLER_LEG = 'caller';
/** Name given to the STREAM leg this function answers on. */
const AGENT_LEG = 'agent';
/**
 * Header carrying the caller's number to the media socket.
 *
 * The STREAM leg has its own callId, minted when the platform dials it, so nothing on the
 * socket can be looked up against the inbound call. `callHeaders` set at dial time arrive
 * both as HTTP headers on the upgrade and inside the `connect` frame, which is the one way
 * to hand the socket something the webhook knew.
 */
const CALLER_HEADER = 'x-caller';

let savedContext: FunctionContext | null = null;
let savedStorage: IFunctionStorage | null = null;

/** The media gateway sends callHeaders as an object; the REST API takes them as an array. */
function readCallHeaders(connectMsg: Record<string, unknown>): Record<string, string> {
  const raw = connectMsg['callHeaders'] ?? connectMsg['callheaders'] ?? connectMsg['headers'];
  const out: Record<string, string> = {};
  if (Array.isArray(raw)) {
    for (const entry of raw as { key?: string; value?: string }[]) {
      if (entry?.key) out[entry.key.toLowerCase()] = entry.value ?? '';
    }
  } else if (raw && typeof raw === 'object') {
    for (const [key, value] of Object.entries(raw as Record<string, unknown>)) {
      out[key.toLowerCase()] = String(value ?? '');
    }
  }
  return out;
}

/** `call.from` is an endpoint object in v2, not a bare string. */
function endpointNumber(value: unknown): string {
  const endpoint = value as { phone?: { number?: string }; sip?: { endpoint?: string } } | undefined;
  return endpoint?.phone?.number ?? endpoint?.sip?.endpoint ?? '';
}

function deriveStreamUrl(): string {
  const fnName = process.env['FUNCTION_NAME'];
  const apiUrl = process.env['API_URL'];
  if (!fnName || !apiUrl) return '';
  if (!/^[a-z0-9][a-z0-9-]{0,51}$/.test(fnName)) return '';
  const match = apiUrl.match(/api\.functions\.(\w+)\.sinchvoice\.org/);
  if (!match) return '';
  return `wss://${fnName}.fn-${match[1]}.sinch.com/stream`;
}

function handleStream(sinchWs: WebSocket): void {
  if (!savedContext) {
    console.error('[realtime-openai] No context — call.incoming not seen yet?');
    sinchWs.close(1011, 'No context');
    return;
  }

  const config = createUniversalConfig(savedContext);
  const apiKey = config.getSecret('OPENAI_API_KEY');
  const model = config.getVariable('OPENAI_MODEL', 'gpt-realtime-2.1-mini');
  const voice = config.getVariable('OPENAI_VOICE', 'coral');
  const businessName = config.getVariable('BUSINESS_NAME', 'Our Business');
  const agentName = config.getVariable('AGENT_NAME', 'Assistant');
  const timezone = config.getVariable('TIMEZONE', 'America/Los_Angeles');
  _escalationPhone = config.getVariable('ESCALATION_PHONE', '');

  if (!apiKey) {
    console.error('[realtime-openai] OPENAI_API_KEY not configured');
    sinchWs.close(1011, 'Missing API key');
    return;
  }

  // Wait for Sinch connect message before opening OpenAI session
  sinchWs.once('message', async (data) => {
    const connectMsg = JSON.parse(data.toString()) as Record<string, unknown>;
    const callId = (connectMsg['callId'] ?? connectMsg['callid'] ?? `call-${Date.now()}`) as string;
    console.log(`[realtime-openai] Call ${callId} — connecting via Agents SDK`);

    sinchWs.send(JSON.stringify({ command: 'answer' }));

    // Initialize conversation tracker
    const tracker: ConversationRecord = {
      callId,
      provider: 'openai',
      caller: readCallHeaders(connectMsg)[CALLER_HEADER] ?? '',
      startedAt: new Date().toISOString(),
      turns: [],
      toolCalls: [],
    };
    activeTrackers.set(callId, tracker);
    const connectTime = Date.now();

    // Create agent with tools and system prompt
    const agent = new RealtimeAgent({
      name: agentName,
      instructions: buildSystemPrompt(businessName, agentName, timezone),
      voice,
      tools: allTools,
    });

    // Create session — 24kHz PCM16 (OpenAI's only supported rate)
    const session = new RealtimeSession(agent, {
      transport: 'websocket',
      model,
      config: {
        audio: {
          input: {
            format: { type: 'audio/pcm', rate: 24000 },
            turnDetection: { type: 'semantic_vad', interruptResponse: true },
          },
          output: {
            format: { type: 'audio/pcm', rate: 24000 },
            voice,
          },
        },
      },
    });

    // Wire up events — SDK uses positional args, not event objects
    let firstAudioSent = false;
    session.on('audio', (event) => {
      if (sinchWs.readyState === WebSocket.OPEN) {
        // Downsample 24kHz → 16kHz for Sinch
        const buf = Buffer.from(event.data);
        const samples24k = new Int16Array(buf.buffer, buf.byteOffset, buf.byteLength / 2);
        const samples16k = resample(samples24k, 24000, 16000);
        sinchWs.send(Buffer.from(samples16k.buffer, samples16k.byteOffset, samples16k.byteLength));
      }
      if (!firstAudioSent) {
        firstAudioSent = true;
        tracker.ttfa_ms = Date.now() - connectTime;
        console.log(`[realtime-openai] TTFA: ${tracker.ttfa_ms}ms`);
      }
    });

    const toolStartTimes = new Map<string, number>();

    session.on('agent_tool_start', (_ctx, _agent, toolDef) => {
      console.log(`[realtime-openai] Tool call: ${toolDef.name}`);
      toolStartTimes.set(toolDef.name, Date.now());
      tracker.toolCalls.push(toolDef.name);
      tracker.turns.push({ role: 'tool', text: toolDef.name, toolName: toolDef.name, timestamp: new Date().toISOString() });
      persistTracker(callId);
    });

    session.on('agent_tool_end', (_ctx, _agent, toolDef, result) => {
      const startTime = toolStartTimes.get(toolDef.name);
      const latencyMs = startTime ? Date.now() - startTime : undefined;
      toolStartTimes.delete(toolDef.name);
      console.log(`[realtime-openai] Tool done: ${toolDef.name}${latencyMs != null ? ` (${latencyMs}ms)` : ''}`);

      // Update the last tool turn with latency
      if (latencyMs != null) {
        const toolTurn = [...tracker.turns].reverse().find(t => t.toolName === toolDef.name);
        if (toolTurn) toolTurn.latency_ms = latencyMs;
      }
      persistTracker(callId);

      // Handle hangup action
      try {
        const parsed = JSON.parse(result) as Record<string, unknown>;
        if (parsed.action === 'hangup') {
          setTimeout(() => sinchWs.close(), 2000);
        }
      } catch { /* non-JSON output, ignore */ }
    });

    session.on('history_added', (item) => {
      if ('role' in item && 'content' in item && Array.isArray(item.content)) {
        const textParts = item.content.filter((c: { type: string }) => c.type === 'text' || c.type === 'input_text');
        if (textParts.length) {
          const text = textParts.map((p: { text?: string; transcript?: string | null }) => p.text ?? p.transcript ?? '').join('');
          const role = item.role as string;
          console.log(`[realtime-openai] ${role}: ${text}`);
          if (text && (role === 'user' || role === 'assistant')) {
            tracker.turns.push({ role: role === 'assistant' ? 'agent' : 'user', text, timestamp: new Date().toISOString() });
            persistTracker(callId);
          }
        }
      }
    });

    // Capture usage from transport events (response.done contains token counts)
    session.on('transport_event', (event) => {
      if (event.type === 'response.done') {
        const resp = event as Record<string, unknown>;
        const response = resp['response'] as Record<string, unknown> | undefined;
        const usage = response?.['usage'] as Record<string, number> | undefined;
        if (usage) {
          tracker.cost = {
            input_tokens: (tracker.cost?.input_tokens ?? 0) + (usage['input_tokens'] ?? 0),
            output_tokens: (tracker.cost?.output_tokens ?? 0) + (usage['output_tokens'] ?? 0),
            audio_tokens: (tracker.cost?.audio_tokens ?? 0) +
              ((usage['input_token_details'] as unknown as Record<string, number> | undefined)?.['audio_tokens'] ?? 0) +
              ((usage['output_token_details'] as unknown as Record<string, number> | undefined)?.['audio_tokens'] ?? 0),
          };
        }
      }
    });

    session.on('audio_interrupted', () => {
      console.log('[realtime-openai] Caller interrupted');
      // Audio already sent to Sinch keeps playing out of its receive buffer for a second or so
      // after the caller talks over the agent, since it is forwarded to sinchWs.send() as soon
      // as each chunk arrives rather than queued locally. `clear` drops that buffer on Sinch's
      // side; it is the same v2 STREAM control frame @sinch/agents sends on barge-in
      // (packages/agents/src/voice/session.ts in sinch-functions-runtime-node).
      if (sinchWs.readyState === WebSocket.OPEN) {
        sinchWs.send(JSON.stringify({ command: 'clear' }));
      }
    });

    session.on('error', (event) => {
      console.error('[realtime-openai] SDK error:', event.error);
    });

    // Connect to OpenAI
    try {
      await session.connect({ apiKey });
      console.log(`[realtime-openai] Connected to OpenAI Realtime (${model}) with ${allTools.length} tools`);

      // Trigger initial greeting via transport layer
      session.transport.sendEvent({ type: 'response.create', response: { instructions: 'Greet the caller warmly.' } } as never);
    } catch (err) {
      console.error('[realtime-openai] Failed to connect:', err);
      sinchWs.close(1011, 'OpenAI connection failed');
      return;
    }

    // Forward Sinch audio → OpenAI (upsample 16kHz → 24kHz)
    sinchWs.on('message', (raw) => {
      if (typeof raw !== 'string') {
        const buf = Buffer.isBuffer(raw) ? raw : Buffer.from(raw as ArrayBuffer);
        const samples16k = new Int16Array(buf.buffer, buf.byteOffset, buf.byteLength / 2);
        const samples24k = resample(samples16k, 16000, 24000);
        const ab = samples24k.buffer.slice(samples24k.byteOffset, samples24k.byteOffset + samples24k.byteLength);
        session.sendAudio(ab as ArrayBuffer);
      }
    });

    sinchWs.on('close', async () => {
      console.log(`[realtime-openai] Sinch WS closed — cleaning up`);
      tracker.endedAt = new Date().toISOString();
      tracker.duration_ms = Date.now() - connectTime;
      await finalizeTracker(callId);
      await flushLogs();
      session.close();
    });

    sinchWs.on('error', (err) => console.error('[realtime-openai] Sinch WS error:', err));
  });
}

// ─── Exported function handlers ───────────────────────────────────────────────

export default {
  setup(runtime: SinchRuntime) {
    runtime.onWebSocket('/stream', (ws) => handleStream(ws as unknown as WebSocket));
  },

  /**
   * Answer the caller into a bridge, then dial this function's own WebSocket into the same
   * bridge as a STREAM leg. The two `endOn*` names are what keeps the caller from sitting on
   * a bridge with nothing on the other side when the media leg drops or never connects; the
   * call-level onHangup ends the media leg when the caller hangs up.
   */
  voiceWebhook: onCall({
    incoming: async (e, context) => {
      savedContext = context;
      savedStorage = context.storage;
      await loadAssets(context);
      const streamUrl = process.env['STREAM_URL'] ?? deriveStreamUrl();
      if (!streamUrl) throw new Error('Cannot determine stream URL — set STREAM_URL env var');

      const stream = dialStream(streamUrl, {
        sampleRate: 16000,
        headers: { [CALLER_HEADER]: endpointNumber(e.call['from']) },
      });

      return {
        callName: CALLER_LEG,
        commands: commands()
          .answer()
          .bridgeCall(BRIDGE)
          .dial(stream, {
            callName: AGENT_LEG,
            onAnswer: (c) => c.bridgeCall(BRIDGE),
            endOnHangup: CALLER_LEG,
            endOnFailure: CALLER_LEG,
          })
          .build(),
        onHangup: commands().hangup(AGENT_LEG).build(),
      };
    },

    // The media socket closing is what finalizes the transcript — this leg's callId is not
    // the STREAM leg's, so there is nothing here to look the record up by.
    completed: async (e) => {
      console.log(`[realtime-openai] ${e.event} — callId ${String(e.call['callId'] ?? '')}`);
      await flushLogs();
    },
  }),

  async conversations(context: FunctionContext, _request: FunctionRequest) {
    try {
      const files = await context.storage.list('conversations/');
      const conversations = [];
      for (const file of files.slice(-20)) {
        try {
          const buf = await context.storage.read(file);
          conversations.push(JSON.parse(buf.toString()));
        } catch { /* skip corrupt */ }
      }
      return createJsonResponse(conversations);
    } catch {
      return createJsonResponse([]);
    }
  },
} satisfies VoiceFunction;
