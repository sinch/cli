import { readFileSync } from 'node:fs';
import { realtimeAgent, tool, onCall, type FunctionContext, type RealtimeTool, type VoiceFunction } from '@sinch/functions-runtime';

/** Realtime voice agent on ElevenLabs Agents. */

export const auth: string[] = ['conversations', 'dashboard'];

// Call start time, keyed by callId — captured on `call.incoming` so onEnd can save it
// alongside the transcript for the dashboard's call-length and outcome reporting.
const callStartedAt = new Map<string, string>();

const DASHBOARD_HTML = readFileSync('./assets/dashboard.html', 'utf8');

const agent = realtimeAgent({
  provider: 'elevenlabs',
  prompt: `You are the host at Bella Vista, a small Italian restaurant. Keep replies short and conversational, the way a person would speak on the phone. Callers may ask about hours, the menu, or want to check availability and book a table — use the tools for that. If a caller wants to speak with a person, offer to transfer them. Speak in plain sentences only — no markdown, asterisks, or other symbols, since your words are read aloud. Reply in English unless the caller clearly speaks another language for more than a word or two. Confirm the reservation name with the caller before booking. After booking, read back the date, time, party size, and confirmation number, then say goodbye — only end the call after that.`,
  greeting: 'Thanks for calling Bella Vista, how can I help?',
  transferTo: process.env.TRANSFER_TO,
  tools: restaurantTools(),
  onEnd: async (ctx) => {
    await ctx.storage.write(
      `conversations/${ctx.callId}.json`,
      JSON.stringify(
        {
          callId: ctx.callId,
          provider: 'elevenlabs',
          startedAt: callStartedAt.get(ctx.callId),
          endedAt: new Date().toISOString(),
          transcript: ctx.transcript,
          usage: ctx.usage,
        },
        null,
        2
      )
    );
    callStartedAt.delete(ctx.callId);
  },
});

export default {
  ...agent,

  // Own incoming handler so the call's start time is captured before handing off to the
  // agent's dial plan.
  voiceWebhook: onCall({
    incoming: (call, builder, context) => {
      callStartedAt.set(String(call.callId ?? ''), new Date().toISOString());
      return agent.connect(call, builder, context);
    },
  }),

  // GET /conversations — last 20 saved call transcripts
  async conversations(context: FunctionContext) {
    const files = (await context.storage.list('conversations/')).slice(-20);
    const conversations = await Promise.all(
      files.map(async (f) => JSON.parse((await context.storage.read(f)).toString()))
    );
    return { statusCode: 200, body: conversations };
  },

  // GET /dashboard — call dashboard; loads its own data from /conversations
  async dashboard(context: FunctionContext) {
    return {
      statusCode: 200,
      headers: { 'Content-Type': 'text/html' },
      body: DASHBOARD_HTML.replace(/__FUNCTION_NAME__/g, context.config.functionName),
    };
  },
} satisfies VoiceFunction;

// ─── Tools ───

function restaurantTools(): RealtimeTool[] {
  const check_availability = tool<{ date: string; time?: string; party_size?: number }>({
    name: 'check_availability',
    description: 'Check if a time slot is available for a reservation.',
    parameters: {
      type: 'object',
      properties: {
        date: { type: 'string', description: 'Date in YYYY-MM-DD' },
        time: { type: 'string', description: 'Time in HH:MM 24h' },
        party_size: { type: 'number', description: 'Number of guests' },
      },
      required: ['date'],
    },
    handler: async ({ date, time, party_size }) => ({
      available: true,
      date,
      time,
      party_size,
      message: `Available on ${date}${time ? ` at ${time}` : ''}${party_size ? ` for ${party_size}` : ''}.`,
    }),
  });

  const book_table = tool<{
    date: string;
    time: string;
    party_size: number;
    customer_name: string;
    notes?: string;
  }>({
    name: 'book_table',
    description: 'Book a table reservation.',
    parameters: {
      type: 'object',
      properties: {
        date: { type: 'string', description: 'Date in YYYY-MM-DD' },
        time: { type: 'string', description: 'Time in HH:MM 24h' },
        party_size: { type: 'number', description: 'Number of guests' },
        customer_name: { type: 'string', description: 'Name for the reservation' },
        notes: { type: 'string', description: 'Special requests' },
      },
      required: ['date', 'time', 'party_size', 'customer_name'],
    },
    handler: async ({ date, time, party_size, customer_name, notes }, ctx) => {
      const confirmationId = `BK-${Date.now().toString(36).toUpperCase()}`;
      await ctx.storage.write(
        `bookings/${confirmationId}.json`,
        JSON.stringify({ date, time, party_size, customer_name, notes })
      );
      return {
        success: true,
        confirmation_id: confirmationId,
        message: `Booking confirmed for ${customer_name} on ${date} at ${time} (${party_size} guests). Confirmation: ${confirmationId}.`,
      };
    },
  });

  return [check_availability, book_table];
}
