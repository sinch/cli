/**
 * Realtime Voice Agent — Deepgram Voice Agent API
 *
 * Bridges Sinch call audio to Deepgram's Voice Agent API.
 * Deepgram orchestrates STT (Nova) + LLM + TTS (Aura) as a single service.
 * Audio flows as raw binary WebSocket frames — no encoding/resampling needed.
 *
 * Built on Voice API v2: the inbound call answers, joins a bridge, and a STREAM leg
 * pointed at this function's own /stream WebSocket is dialled into the same bridge.
 * Media on that leg is 16 kHz PCM, the same framing the handler below already expects.
 *
 * Uses raw WebSocket (not @deepgram/sdk) because the SDK v5 can't handle
 * binary audio frames — its message handler calls JSON.parse on all data.
 *
 * Edit customer-prompt.md and knowledge.md to customize behavior.
 * Tool handlers below define what actions the agent can take.
 */
import type { FunctionContext, FunctionRequest, SinchRuntime, VoiceFunction, IFunctionStorage } from '@sinch/functions-runtime';
import { createUniversalConfig, createJsonResponse, onCall } from '@sinch/functions-runtime';
import { commands, dialStream } from '@sinch/functions-runtime/voice/v2';
import WebSocket from 'ws';

/** Bridge the caller and the media leg meet in. */
const BRIDGE = 'bridge';
/** Name this response gives the caller's leg — only `call.incoming` may name it. */
const CALLER_LEG = 'caller';
/** Name of the STREAM leg carrying audio to /stream. */
const STREAM_LEG = 'stream';
/**
 * Call headers planted on the STREAM leg.
 *
 * A v2 STREAM leg gets its own callId, minted when the leg is dialled, so the socket cannot
 * tell which call it belongs to on its own. Every `callHeaders` pair arrives inside the
 * `connect` frame, which is how the conversation record ends up filed under the callId that
 * `call.hangup` will later report.
 */
const CALL_ID_HEADER = 'x-call-id';
const CALLER_HEADER = 'x-caller';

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

const activeTrackers = new Map<string, ConversationRecord>();

async function persistTracker(callId: string) {
  const tracker = activeTrackers.get(callId);
  if (!tracker || !savedStorage) return;
  try {
    await savedStorage.write(`conversations/${callId}.json`, JSON.stringify(tracker, null, 2));
  } catch (err) {
    console.error(`[realtime-deepgram] Failed to persist tracker:`, err);
  }
}

async function finalizeTracker(callId: string) {
  await persistTracker(callId);
  activeTrackers.delete(callId);
}

// ─── Tool definitions (same business logic as ai-voice-agent) ─────────────────

const toolFunctions = [
  {
    name: 'escalate_to_human',
    description: 'Transfer the call to a human agent or end conversation if abusive.',
    parameters: { type: 'object', properties: { reason: { type: 'string' }, summary: { type: 'string' } }, required: ['reason', 'summary'] },
  },
  {
    name: 'hangup_call',
    description: 'End the call gracefully after saying goodbye.',
    parameters: { type: 'object', properties: {} },
  },
  {
    name: 'save_customer_preference',
    description: "Save a caller's name or dietary preferences for future calls.",
    parameters: { type: 'object', properties: { name: { type: 'string' }, dietary_notes: { type: 'string' } } },
  },
  {
    name: 'check_availability',
    description: 'Check if a time slot is available for a reservation.',
    parameters: { type: 'object', properties: { date: { type: 'string' }, time: { type: 'string' }, party_size: { type: 'number' } }, required: ['date'] },
  },
  {
    name: 'book_table',
    description: 'Book a table reservation. Ask ONE question at a time to collect all fields before calling this.',
    parameters: { type: 'object', properties: { date: { type: 'string' }, time: { type: 'string' }, party_size: { type: 'number' }, customer_name: { type: 'string' }, notes: { type: 'string' } }, required: ['date', 'time', 'party_size', 'customer_name'] },
  },
  {
    name: 'lookup_reservations',
    description: 'Look up existing reservations for this caller.',
    parameters: { type: 'object', properties: {} },
  },
  {
    name: 'cancel_reservation',
    description: 'Cancel a reservation by confirmation ID.',
    parameters: { type: 'object', properties: { reservation_id: { type: 'string' } }, required: ['reservation_id'] },
  },
  {
    name: 'get_menu',
    description: 'Get menu information. Describe items from the knowledge base.',
    parameters: { type: 'object', properties: { category: { type: 'string' } } },
  },
  {
    name: 'get_hours',
    description: 'Get operating hours. Read from the knowledge base.',
    parameters: { type: 'object', properties: { day: { type: 'string' } } },
  },
  {
    name: 'place_order',
    description: 'Take a food or drink order. Ask ONE question at a time. Confirm the complete order before calling this.',
    parameters: { type: 'object', properties: { items: { type: 'array', items: { type: 'string' } }, order_type: { type: 'string', enum: ['pickup', 'delivery', 'dine_in'] }, delivery_address: { type: 'string' }, notes: { type: 'string' } }, required: ['items', 'order_type'] },
  },
];

// ─── Tool execution ───────────────────────────────────────────────────────────

const simulateFinalizeLatency = () => new Promise<void>(r => setTimeout(r, 500 + Math.random() * 300));

async function executeTool(name: string, args: Record<string, unknown>, escalationPhone: string): Promise<Record<string, unknown>> {
  switch (name) {
    case 'escalate_to_human': {
      const { reason, summary } = args as { reason: string; summary: string };
      if (reason === 'abuse') return { action: 'end_conversation', message: 'Conversation ended.', summary };
      return { action: 'transfer', transfer_to: escalationPhone, reason, summary, message: `Transferring you now. Reason: ${reason}.` };
    }
    case 'hangup_call':
      return { action: 'hangup', message: 'Call ended.' };
    case 'save_customer_preference': {
      const { name: prefName, dietary_notes } = args as { name?: string; dietary_notes?: string };
      if (!prefName && !dietary_notes) return { success: false, message: 'No preference data provided.' };
      const saved: string[] = [];
      if (prefName) saved.push(`name: "${prefName}"`);
      if (dietary_notes) saved.push(`dietary notes: "${dietary_notes}"`);
      return { success: true, message: `Saved ${saved.join(', ')} for this caller.` };
    }
    case 'check_availability': {
      const { date, time, party_size } = args as { date: string; time?: string; party_size?: number };
      return { available: true, date, time, party_size, message: `Available on ${date}${time ? ` at ${time}` : ''}${party_size ? ` for ${party_size}` : ''}.` };
    }
    case 'book_table': {
      await simulateFinalizeLatency();
      const { date, time, party_size, customer_name, notes } = args as { date: string; time: string; party_size: number; customer_name: string; notes?: string };
      const confirmationId = `BK-${Date.now().toString(36).toUpperCase()}`;
      return { success: true, confirmation_id: confirmationId, date, time, party_size, customer_name, notes, message: `Booking confirmed for ${customer_name} on ${date} at ${time} (${party_size} guests). Confirmation: ${confirmationId}.` };
    }
    case 'lookup_reservations':
      return { found: false, message: 'No upcoming reservations found for this phone number.' };
    case 'cancel_reservation': {
      const { reservation_id } = args as { reservation_id: string };
      return { success: true, reservation_id, message: `Reservation ${reservation_id} has been cancelled.` };
    }
    case 'get_menu': {
      const { category } = args as { category?: string };
      return { message: category ? `Here are the ${category} items.` : 'Here is our full menu.', hint: 'Describe menu items from the knowledge base.' };
    }
    case 'get_hours': {
      const { day } = args as { day?: string };
      return { message: day ? `Here are our hours for ${day}.` : 'Here are our operating hours.', hint: 'Read hours from the knowledge base.' };
    }
    case 'place_order': {
      await simulateFinalizeLatency();
      const { items, order_type, delivery_address, notes } = args as { items: string[]; order_type: string; delivery_address?: string; notes?: string };
      const orderId = `ORD-${Date.now().toString(36).toUpperCase()}`;
      return { success: true, order_id: orderId, items, order_type, delivery_address, notes, message: `Order placed (${orderId}): ${items.join(', ')} — ${order_type}.` };
    }
    default:
      return { error: `Unknown tool: ${name}` };
  }
}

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

// ─── Console log capture ─────────────────────────────────────────────────────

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

// ─── Sinch STREAM leg WebSocket bridge ────────────────────────────────────────

let savedContext: FunctionContext | null = null;
let savedStorage: IFunctionStorage | null = null;

/**
 * Read one call header out of a v2 `connect` frame.
 *
 * The frame's spelling is not pinned down: headers arrive under `callHeaders`, `callheaders`
 * or `headers`, either as an object or as the `{ key, value }` array the `dial` command sent.
 */
function readCallHeader(connectMsg: Record<string, unknown>, name: string): string {
  const raw = connectMsg['callHeaders'] ?? connectMsg['callheaders'] ?? connectMsg['headers'];
  if (Array.isArray(raw)) {
    const hit = (raw as { key?: string; value?: string }[]).find(e => e?.key?.toLowerCase() === name);
    return hit?.value ?? '';
  }
  if (raw && typeof raw === 'object') {
    const hit = Object.entries(raw as Record<string, unknown>).find(([k]) => k.toLowerCase() === name);
    return hit ? String(hit[1] ?? '') : '';
  }
  return '';
}

/** Pull the caller's address out of a v2 endpoint object — `call.from` is not a bare string. */
function endpointAddress(value: unknown): string {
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
    console.error('[realtime-deepgram] No context — startup has not completed');
    sinchWs.close(1011, 'No context');
    return;
  }

  const config = createUniversalConfig(savedContext);
  const apiKey = config.getSecret('DEEPGRAM_API_KEY');
  const sttModel = config.getVariable('DG_STT_MODEL', 'nova-3');
  const ttsVoice = config.getVariable('DG_TTS_VOICE', 'aura-2-thalia-en');
  const llmProvider = config.getVariable('DG_LLM_PROVIDER', 'open_ai');
  const llmModel = config.getVariable('DG_LLM_MODEL', 'gpt-5.4-nano');
  const businessName = config.getVariable('BUSINESS_NAME', 'Our Business');
  const agentName = config.getVariable('AGENT_NAME', 'Assistant');
  const timezone = config.getVariable('TIMEZONE', 'America/Los_Angeles');
  const escalationPhone = config.getVariable('ESCALATION_PHONE', '');

  if (!apiKey) {
    console.error('[realtime-deepgram] DEEPGRAM_API_KEY not configured');
    sinchWs.close(1011, 'Missing API key');
    return;
  }

  // Wait for Sinch connect message
  sinchWs.once('message', (data) => {
    const connectMsg = JSON.parse(data.toString()) as Record<string, unknown>;
    // The header wins: it names the caller's leg, which is the leg `call.hangup` reports.
    // The frame's own callId belongs to the STREAM leg and nothing else ever sees it.
    const callId = readCallHeader(connectMsg, CALL_ID_HEADER)
      || ((connectMsg['callId'] ?? connectMsg['callid'] ?? `call-${Date.now()}`) as string);
    console.log(`[realtime-deepgram] Call ${callId} — connecting to Deepgram Agent`);

    sinchWs.send(JSON.stringify({ command: 'answer' }));

    // Initialize conversation tracker
    const tracker: ConversationRecord = {
      callId,
      provider: 'deepgram',
      caller: readCallHeader(connectMsg, CALLER_HEADER),
      startedAt: new Date().toISOString(),
      turns: [],
      toolCalls: [],
    };
    activeTrackers.set(callId, tracker);
    const connectTime = Date.now();

    // Open WebSocket to Deepgram Agent API
    const dgWs = new WebSocket('wss://agent.deepgram.com/v1/agent/converse', {
      headers: { 'Authorization': `Token ${apiKey}` },
    });

    let settingsSent = false;

    dgWs.on('message', async (raw, isBinary) => {
      if (isBinary) {
        // Binary = TTS audio from Deepgram → forward directly to Sinch
        if (sinchWs.readyState === WebSocket.OPEN) {
          sinchWs.send(raw as Buffer);
        }
        return;
      }

      // JSON control messages
      const msg = JSON.parse(raw.toString()) as Record<string, unknown>;

      switch (msg['type']) {
        case 'Welcome':
          console.log(`[realtime-deepgram] Connected (request: ${msg['request_id']})`);

          // Send settings immediately after Welcome
          dgWs.send(JSON.stringify({
            type: 'Settings',
            audio: {
              input: { encoding: 'linear16', sample_rate: 16000 },
              output: { encoding: 'linear16', sample_rate: 16000, container: 'none' },
            },
            agent: {
              listen: {
                provider: { type: 'deepgram', model: sttModel },
              },
              think: {
                provider: { type: llmProvider, model: llmModel },
                prompt: buildSystemPrompt(businessName, agentName, timezone),
                functions: toolFunctions,
              },
              speak: {
                provider: { type: 'deepgram', model: ttsVoice },
              },
              greeting: `Hello! Thanks for calling ${businessName}. How can I help you?`,
            },
          }));
          break;

        case 'SettingsApplied':
          console.log(`[realtime-deepgram] Settings applied with ${toolFunctions.length} tools`);
          settingsSent = true;
          break;

        case 'FunctionCallRequest': {
          const functions = msg['functions'] as Array<{ id: string; name: string; arguments: string; client_side?: boolean }>;
          for (const fn of functions) {
            console.log(`[realtime-deepgram] Tool call: ${fn.name}`);
            tracker.toolCalls.push(fn.name);
            try {
              const args = JSON.parse(fn.arguments) as Record<string, unknown>;
              const toolStart = Date.now();
              const result = await executeTool(fn.name, args, escalationPhone);
              const toolLatency = Date.now() - toolStart;

              console.log(`[realtime-deepgram] Tool done: ${fn.name} (${toolLatency}ms)`);
              tracker.turns.push({ role: 'tool', text: fn.name, toolName: fn.name, timestamp: new Date().toISOString(), latency_ms: toolLatency });
              persistTracker(callId);

              dgWs.send(JSON.stringify({
                type: 'FunctionCallResponse',
                id: fn.id,
                name: fn.name,
                content: JSON.stringify(result),
              }));

              if (result.action === 'hangup') {
                setTimeout(() => sinchWs.close(), 2000);
              }
            } catch (err) {
              console.error(`[realtime-deepgram] Tool execution error:`, err);
              dgWs.send(JSON.stringify({
                type: 'FunctionCallResponse',
                id: fn.id,
                name: fn.name,
                content: JSON.stringify({ error: 'Tool execution failed' }),
              }));
            }
          }
          break;
        }

        case 'UserStartedSpeaking':
          console.log('[realtime-deepgram] Caller speaking...');
          // Audio already sent to Sinch keeps playing out of its receive buffer for a second or
          // so after the caller talks over the agent, since each Deepgram audio frame is
          // forwarded to sinchWs.send() as soon as it arrives rather than queued locally.
          // `clear` drops that buffer on Sinch's side; it is the same v2 STREAM control frame
          // @sinch/agents sends on barge-in (packages/agents/src/voice/session.ts in
          // sinch-functions-runtime-node).
          if (sinchWs.readyState === WebSocket.OPEN) {
            sinchWs.send(JSON.stringify({ command: 'clear' }));
          }
          break;

        case 'AgentStartedSpeaking': {
          const latency = msg['total_latency'] as number | undefined;
          console.log(`[realtime-deepgram] Agent responding (latency: ${latency}ms)`);
          if (!tracker.ttfa_ms) {
            tracker.ttfa_ms = Date.now() - connectTime;
            console.log(`[realtime-deepgram] TTFA: ${tracker.ttfa_ms}ms`);
          }
          break;
        }

        case 'ConversationText': {
          const role = msg['role'] as string;
          const text = msg['content'] as string;
          if (role && text) {
            console.log(`[realtime-deepgram] ${role}: ${text}`);
            tracker.turns.push({ role: role === 'assistant' ? 'agent' : 'user', text, timestamp: new Date().toISOString() });
            persistTracker(callId);
          }
          break;
        }

        case 'Error':
          console.error('[realtime-deepgram] API error:', JSON.stringify(msg));
          break;

        case 'Warning':
          console.warn('[realtime-deepgram] Warning:', JSON.stringify(msg));
          break;
      }
    });

    // Forward Sinch audio → Deepgram as raw binary frames
    sinchWs.on('message', (raw) => {
      if (!settingsSent || dgWs.readyState !== WebSocket.OPEN) return;

      if (raw instanceof Buffer || raw instanceof ArrayBuffer) {
        dgWs.send(raw as Buffer);
      }
    });

    dgWs.on('error', (err) => console.error('[realtime-deepgram] DG WS error:', err));
    dgWs.on('close', (code, reason) => {
      console.log(`[realtime-deepgram] DG WS closed: ${code} ${reason}`);
      if (sinchWs.readyState === WebSocket.OPEN) sinchWs.close();
    });

    sinchWs.on('close', async () => {
      console.log(`[realtime-deepgram] Sinch WS closed — cleaning up`);
      tracker.endedAt = new Date().toISOString();
      await persistTracker(callId);
      await flushLogs();
      if (dgWs.readyState === WebSocket.OPEN) dgWs.close();
    });

    sinchWs.on('error', (err) => console.error('[realtime-deepgram] Sinch WS error:', err));
  });
}

// ─── Exported function handlers ───────────────────────────────────────────────

export default {
  setup(runtime: SinchRuntime) {
    // The media socket needs config and storage, and it opens before any request has been
    // served — so the context comes from startup rather than from a call handler.
    runtime.onStartup(async (context: FunctionContext) => {
      savedContext = context;
      savedStorage = context.storage;
      await loadAssets(context);
    });
    runtime.onWebSocket('/stream', (ws) => handleStream(ws as unknown as WebSocket));
  },

  /**
   * Voice API v2 call lifecycle.
   *
   * `incoming` answers the caller, puts them on a bridge, and dials a STREAM leg pointed at
   * this function's own /stream into the same bridge. Naming any `dial` event detaches the
   * service webhook from all six outcomes of that leg, so `endOnHangup`/`endOnFailure` name
   * the caller's leg: a media leg that drops, or never connects, must not leave the caller on
   * a bridge with nothing on the other side. `onHangup` closes the other direction — the
   * caller hanging up ends the STREAM leg rather than leaving it billing to the call ceiling.
   */
  voiceWebhook: onCall({
    incoming: (event) => {
      const streamUrl = process.env['STREAM_URL'] ?? deriveStreamUrl();
      if (!streamUrl) throw new Error('Cannot determine stream URL — set STREAM_URL env var');

      const call = event.call ?? {};
      const callId = String(call['callId'] ?? '');
      const caller = endpointAddress(call['from']);

      return {
        callName: CALLER_LEG,
        commands: commands()
          .answer()
          .bridgeCall(BRIDGE)
          .dial(dialStream(streamUrl, {
            sampleRate: 16000,
            headers: { [CALL_ID_HEADER]: callId, [CALLER_HEADER]: caller },
          }), {
            callName: STREAM_LEG,
            onAnswer: c => c.bridgeCall(BRIDGE),
            endOnHangup: CALLER_LEG,
            endOnFailure: CALLER_LEG,
          })
          .build(),
        onHangup: [{ command: 'hangup' as const, callName: STREAM_LEG }],
      };
    },

    completed: async (event) => {
      const call = event.call ?? {};
      const callId = String(call['callId'] ?? '');
      const tracker = activeTrackers.get(callId);
      if (tracker) {
        tracker.endedAt = new Date().toISOString();
        tracker.duration_ms = Date.parse(tracker.endedAt) - Date.parse(tracker.startedAt);
      }
      console.log(`[realtime-deepgram] ${event.event} — call ${callId}`);
      await finalizeTracker(callId);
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
