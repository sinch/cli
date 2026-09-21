/**
 * Realtime Voice Agent — Google Gemini Live API (Voice API v2)
 *
 * An inbound call arrives as a `call.incoming` webhook. The reply answers the caller, puts
 * that leg on a bridge, and dials a second leg to this function's own WebSocket handler —
 * a STREAM endpoint at 16 kHz — into the same bridge. Audio then flows on that socket: a JSON
 * connect frame, a `{"command":"answer"}` reply, then raw PCM16 frames in both directions.
 *
 * Edit customer-prompt.md and knowledge.md to customize behavior.
 * Tool handlers below define what actions the agent can take.
 */
import type { FunctionContext, FunctionRequest, SinchRuntime, VoiceFunction, IFunctionStorage } from '@sinch/functions-runtime';
import { createUniversalConfig, createJsonResponse, onCall } from '@sinch/functions-runtime';
import { commands, dialStream, type Plan } from '@sinch/functions-runtime/voice/v2';
import { GoogleGenAI, Modality, Type } from '@google/genai';
import WebSocket from 'ws';

/** Bridge the caller leg and the media leg meet on. */
const BRIDGE_NAME = 'bridge';
/** Leg names, unique among the live legs of one call. */
const CALLER_LEG = 'caller';
const STREAM_LEG = 'stream';
/**
 * Header carrying the caller leg's callId to the media socket.
 *
 * The STREAM leg is minted with its own callId, so the id the socket reports is not the one
 * `call.hangup` reports. Sending the caller's id in `callHeaders` is what keeps one
 * conversation record per call instead of two.
 */
const CALL_ID_HEADER = 'x-sinch-call-id';

// ─── Conversation tracking ────────────────────────────────────────��─────────

interface ConversationTurn {
  role: 'user' | 'agent' | 'tool';
  text: string;
  toolName?: string;
  latency_ms?: number;
  timestamp: string;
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
let savedStorage: IFunctionStorage | null = null;

function startTracker(callId: string, caller: string): ConversationRecord {
  const existing = activeTrackers.get(callId);
  if (existing) return existing;
  const tracker: ConversationRecord = {
    callId,
    provider: 'google',
    caller,
    startedAt: new Date().toISOString(),
    turns: [],
    toolCalls: [],
  };
  activeTrackers.set(callId, tracker);
  return tracker;
}

async function persistTracker(callId: string) {
  const tracker = activeTrackers.get(callId);
  if (!tracker || !savedStorage) return;
  try {
    await savedStorage.write(`conversations/${callId}.json`, JSON.stringify(tracker, null, 2));
  } catch (err) {
    console.error(`[realtime-google] Failed to persist tracker:`, err);
  }
}

async function finalizeTracker(callId: string) {
  await persistTracker(callId);
  activeTrackers.delete(callId);
}

// ─── Audio resampling (24kHz → 16kHz for output only) ──────────────────────────

function downsample24kTo16k(input: Buffer): Buffer {
  const inputSamples = input.length / 2;
  const outputSamples = Math.floor(inputSamples * 2 / 3);
  const output = Buffer.alloc(outputSamples * 2);
  for (let i = 0; i < outputSamples; i++) {
    const srcPos = i * 1.5;
    const srcIdx = Math.floor(srcPos);
    const frac = srcPos - srcIdx;
    const s0 = input.readInt16LE(srcIdx * 2);
    const s1 = srcIdx + 1 < inputSamples ? input.readInt16LE((srcIdx + 1) * 2) : s0;
    output.writeInt16LE(Math.max(-32768, Math.min(32767, Math.round(s0 + frac * (s1 - s0)))), i * 2);
  }
  return output;
}

// ─── Tool definitions (same business logic as ai-voice-agent) ─────────────────

const S = Type.STRING;
const N = Type.NUMBER;
const O = Type.OBJECT;
const A = Type.ARRAY;

const toolDeclarations = [{
  functionDeclarations: [
    {
      name: 'escalate_to_human',
      description: 'Transfer the call to a human agent or end conversation if abusive.',
      parameters: { type: O, properties: { reason: { type: S }, summary: { type: S } }, required: ['reason', 'summary'] },
    },
    {
      name: 'hangup_call',
      description: 'End the call gracefully after saying goodbye.',
      parameters: { type: O, properties: {} },
    },
    {
      name: 'save_customer_preference',
      description: "Save a caller's name or dietary preferences for future calls.",
      parameters: { type: O, properties: { name: { type: S }, dietary_notes: { type: S } } },
    },
    {
      name: 'check_availability',
      description: 'Check if a time slot is available for a reservation.',
      parameters: { type: O, properties: { date: { type: S }, time: { type: S }, party_size: { type: N } }, required: ['date'] },
    },
    {
      name: 'book_table',
      description: 'REQUIRED: Call this tool to book a table reservation. You MUST call this whenever a customer wants to make a reservation.',
      parameters: { type: O, properties: { date: { type: S, description: 'Date in YYYY-MM-DD' }, time: { type: S, description: 'Time in HH:MM 24h' }, party_size: { type: N, description: 'Number of guests' }, customer_name: { type: S, description: 'Name for the reservation' }, notes: { type: S, description: 'Special requests' } }, required: ['date', 'time', 'party_size', 'customer_name'] },
    },
    {
      name: 'lookup_reservations',
      description: 'Look up existing reservations for this caller.',
      parameters: { type: O, properties: {} },
    },
    {
      name: 'cancel_reservation',
      description: 'Cancel a reservation by confirmation ID.',
      parameters: { type: O, properties: { reservation_id: { type: S } }, required: ['reservation_id'] },
    },
    {
      name: 'get_menu',
      description: 'Get menu information. Describe items from the knowledge base.',
      parameters: { type: O, properties: { category: { type: S } } },
    },
    {
      name: 'get_hours',
      description: 'Get operating hours. Read from the knowledge base.',
      parameters: { type: O, properties: { day: { type: S } } },
    },
    {
      name: 'place_order',
      description: 'REQUIRED: Call this tool to place a food or drink order. You MUST call this whenever a customer wants to order. Send whatever items you have collected so far.',
      parameters: { type: O, properties: { items: { type: A, items: { type: S }, description: 'List of items ordered' }, order_type: { type: S, enum: ['pickup', 'delivery', 'dine_in'], description: 'How they want the order' }, delivery_address: { type: S, description: 'Address for delivery orders' }, notes: { type: S, description: 'Special requests' } }, required: ['items', 'order_type'] },
    },
  ],
}];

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
    + `\n\nCurrent timezone: ${timezone}. Today is ${dateStr}.`
    + `\n\nCRITICAL — FUNCTION CALLING:\nYou have tools available. You MUST call place_order when the caller wants to order food/drinks. You MUST call book_table when the caller wants a reservation. NEVER handle orders or bookings conversationally — ALWAYS use the tool. The tool returns confirmation — read that back to the caller.`;
}

// ─── Console log capture to S3 ──────────────────────────────────────────────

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

/**
 * Read `callHeaders` out of the `connect` frame, lower-casing keys.
 *
 * The media gateway sends them as an object (`{"x-a":"b"}`); the REST API takes them as a
 * `{key, value}` list. Both spellings are accepted so one reader covers either.
 */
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

function deriveStreamUrl(): string {
  const fnName = process.env['FUNCTION_NAME'];
  const apiUrl = process.env['API_URL'];
  if (!fnName || !apiUrl) return '';
  if (!/^[a-z0-9][a-z0-9-]{0,51}$/.test(fnName)) return '';
  const match = apiUrl.match(/api\.functions\.(\w+)\.sinchvoice\.org/);
  if (!match) return '';
  return `wss://${fnName}.fn-${match[1]}.sinch.com/stream`;
}

async function handleStream(sinchWs: WebSocket): Promise<void> {
  if (!savedContext) {
    console.error('[realtime-google] No context — call.incoming not handled yet?');
    sinchWs.close(1011, 'No context');
    return;
  }

  const config = createUniversalConfig(savedContext);
  const apiKey = config.getSecret('GOOGLE_API_KEY');
  const model = config.getVariable('GEMINI_MODEL', 'gemini-3.1-flash-live-preview');
  const voice = config.getVariable('GEMINI_VOICE', 'Kore');
  const businessName = config.getVariable('BUSINESS_NAME', 'Our Business');
  const agentName = config.getVariable('AGENT_NAME', 'Assistant');
  const timezone = config.getVariable('TIMEZONE', 'America/Los_Angeles');
  const escalationPhone = config.getVariable('ESCALATION_PHONE', '');

  if (!apiKey) {
    console.error('[realtime-google] GOOGLE_API_KEY not configured');
    sinchWs.close(1011, 'Missing API key');
    return;
  }

  // Wait for Sinch connect message
  sinchWs.once('message', async (data) => {
    const connectMsg = JSON.parse(data.toString()) as Record<string, unknown>;
    // The caller leg's id, planted at dial time — the media leg's own id belongs to no webhook.
    const callId =
      readCallHeaders(connectMsg)[CALL_ID_HEADER] ||
      ((connectMsg['callId'] ?? connectMsg['callid'] ?? `call-${Date.now()}`) as string);
    console.log(`[realtime-google] Call ${callId} — connecting to Gemini Live`);

    sinchWs.send(JSON.stringify({ command: 'answer' }));

    const tracker = startTracker(callId, '');
    const connectTime = Date.now();

    const ai = new GoogleGenAI({ apiKey });

    let session: Awaited<ReturnType<typeof ai.live.connect>>;
    try {
      session = await ai.live.connect({
        model,
        config: {
          responseModalities: [Modality.AUDIO],
          systemInstruction: {
            parts: [{ text: buildSystemPrompt(businessName, agentName, timezone) }],
          },
          speechConfig: {
            voiceConfig: {
              prebuiltVoiceConfig: { voiceName: voice },
            },
          },
          tools: toolDeclarations,
          inputAudioTranscription: {},
          outputAudioTranscription: {},
          realtimeInputConfig: {
            automaticActivityDetection: {
              disabled: false,
              silenceDurationMs: 500,
              prefixPaddingMs: 20,
            },
            activityHandling: 'START_OF_ACTIVITY_INTERRUPTS' as never,
          },
        },
        callbacks: {
          onopen: () => console.log(`[realtime-google] Connected to Gemini Live (${model})`),
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          onmessage: async (msg: any) => {
            // Audio output from Gemini
            const content = msg.serverContent;
            if (content?.modelTurn?.parts) {
              for (const part of content.modelTurn.parts) {
                if (part.inlineData?.data && sinchWs.readyState === WebSocket.OPEN) {
                  const raw24k = Buffer.from(part.inlineData.data as string, 'base64');
                  const resampled16k = downsample24kTo16k(raw24k);
                  sinchWs.send(resampled16k);
                  if (!tracker.ttfa_ms) {
                    tracker.ttfa_ms = Date.now() - connectTime;
                    console.log(`[realtime-google] TTFA: ${tracker.ttfa_ms}ms`);
                  }
                }
              }
            }

            // Interruption
            if (content?.interrupted === true) {
              console.log('[realtime-google] Caller interrupted');
              // Audio already sent to Sinch keeps playing out of its receive buffer for a
              // second or so after the caller talks over the agent, since each downsampled
              // Gemini audio chunk is forwarded to sinchWs.send() as soon as it arrives rather
              // than queued locally. `clear` drops that buffer on Sinch's side; it is the same
              // v2 STREAM control frame @sinch/agents sends on barge-in
              // (packages/agents/src/voice/session.ts in sinch-functions-runtime-node).
              if (sinchWs.readyState === WebSocket.OPEN) {
                sinchWs.send(JSON.stringify({ command: 'clear' }));
              }
            }

            // Transcriptions
            if (content?.inputTranscription?.text) {
              const text = content.inputTranscription.text as string;
              console.log(`[realtime-google] Caller: ${text}`);
              tracker.turns.push({ role: 'user', text, timestamp: new Date().toISOString() });
              persistTracker(callId);
            }
            if (content?.outputTranscription?.text) {
              const text = content.outputTranscription.text as string;
              console.log(`[realtime-google] Agent: ${text}`);
              tracker.turns.push({ role: 'agent', text, timestamp: new Date().toISOString() });
              persistTracker(callId);
            }

            // Usage metadata
            const usageMeta = msg.usageMetadata as { totalTokenCount?: number; promptTokenCount?: number; candidatesTokenCount?: number } | undefined;
            if (usageMeta?.totalTokenCount) {
              tracker.cost = {
                input_tokens: usageMeta.promptTokenCount ?? 0,
                output_tokens: usageMeta.candidatesTokenCount ?? 0,
              };
            }

            // Function calling
            const toolCall = msg.toolCall as { functionCalls?: Array<{ id: string; name: string; args: Record<string, unknown> }> } | undefined;
            if (toolCall?.functionCalls) {
              const functionResponses = [];
              for (const fc of toolCall.functionCalls) {
                console.log(`[realtime-google] Tool call: ${fc.name}`);
                const toolStart = Date.now();
                const result = await executeTool(fc.name, fc.args, escalationPhone);
                const toolLatency = Date.now() - toolStart;
                console.log(`[realtime-google] Tool done: ${fc.name} (${toolLatency}ms)`);
                tracker.toolCalls.push(fc.name);
                tracker.turns.push({ role: 'tool', text: fc.name, toolName: fc.name, latency_ms: toolLatency, timestamp: new Date().toISOString() });
                persistTracker(callId);

                if (result.action === 'hangup') {
                  setTimeout(() => sinchWs.close(), 2000);
                }

                functionResponses.push({ id: fc.id, name: fc.name, response: { result: JSON.stringify(result) } });
              }
              session.sendToolResponse({ functionResponses });
            }
          },
          onerror: (e: Error) => console.error('[realtime-google] Gemini error:', e.message),
          onclose: () => {
            console.log('[realtime-google] Gemini session closed');
            if (sinchWs.readyState === WebSocket.OPEN) sinchWs.close();
          },
        },
      });
    } catch (err) {
      console.error('[realtime-google] Failed to connect to Gemini:', err);
      sinchWs.close(1011, 'Gemini connection failed');
      return;
    }

    // Trigger initial greeting — send text prompt so model speaks first
    session.sendRealtimeInput({ text: 'A caller just connected. Greet them warmly.' });

    // Forward Sinch audio → Gemini (16kHz PCM16 — native format, no resampling needed)
    sinchWs.on('message', (raw) => {
      if (typeof raw !== 'string') {
        const buf = Buffer.isBuffer(raw) ? raw : Buffer.from(raw as ArrayBuffer);
        session.sendRealtimeInput({
          audio: { data: buf.toString('base64'), mimeType: 'audio/pcm;rate=16000' },
        });
      }
    });

    sinchWs.on('close', async () => {
      console.log(`[realtime-google] Sinch WS closed — cleaning up`);
      session.close();
      tracker.endedAt = new Date().toISOString();
      await persistTracker(callId);
      await flushLogs();
    });

    sinchWs.on('error', (err) => console.error('[realtime-google] Sinch WS error:', err));
  });
}

// ─── Voice v2 call plan ───────────────────────────────────────────────────────

/**
 * Answer the caller and dial this function's media socket into the same bridge.
 *
 * `endOnHangup` and `endOnFailure` both name the caller leg, so a media leg that drops or
 * never connects cannot strand the caller on an empty bridge. The call-level `onHangup`
 * closes the socket when the caller hangs up.
 *
 * @param callId - The caller leg's id, planted in `callHeaders` so the socket can correlate
 */
function planStreamOnCallerLeg(callId: string): Plan {
  const streamUrl = process.env['STREAM_URL'] ?? deriveStreamUrl();
  if (!streamUrl) throw new Error('Cannot determine stream URL — set STREAM_URL env var');

  return {
    callName: CALLER_LEG,
    commands: commands()
      .answer()
      .bridgeCall(BRIDGE_NAME)
      .dial(dialStream(streamUrl, { sampleRate: 16000, headers: { [CALL_ID_HEADER]: callId } }), {
        callName: STREAM_LEG,
        onAnswer: (c) => c.bridgeCall(BRIDGE_NAME),
        endOnHangup: CALLER_LEG,
        endOnFailure: CALLER_LEG,
      })
      .build(),
    onHangup: commands().hangup(STREAM_LEG).build(),
  };
}

/**
 * Pull a phone number out of a v2 endpoint. `call.from` is an object, not a bare string, so a
 * blind `String()` files every call in the conversation log under `[object Object]`.
 */
function endpointNumber(value: unknown): string {
  if (typeof value === 'string') return value;
  if (value && typeof value === 'object') {
    const e = value as { phone?: { number?: string }; sip?: { endpoint?: string } };
    return e.phone?.number ?? e.sip?.endpoint ?? '';
  }
  return '';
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

  voiceWebhook: onCall({
    incoming: (event) => {
      const call = event.call ?? {};
      const callId = String(call['callId'] ?? '');
      startTracker(callId, endpointNumber(call['from']));
      console.log(`[realtime-google] Incoming call ${callId}`);
      return planStreamOnCallerLeg(callId);
    },

    completed: async (event) => {
      const call = event.call ?? {};
      const callId = String(call['callId'] ?? '');
      const tracker = activeTrackers.get(callId);
      if (tracker) {
        tracker.endedAt = new Date().toISOString();
        tracker.duration_ms = Date.parse(tracker.endedAt) - Date.parse(tracker.startedAt);
      }
      console.log(`[realtime-google] Call ${callId} ended (${event.event})`);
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
