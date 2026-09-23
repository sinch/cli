/**
 * Voice Relay Echo: call in, say something, hear it back.
 *
 * Sinch turns the caller's speech into text and our text back into speech; this function only
 * ever sees text. No API keys needed. GET / shows a live transcript.
 */
import type { VoiceFunction } from '@sinch/functions-runtime';
import { onCall, voiceRelay } from '@sinch/functions-runtime/voice';

interface Line {
  timestamp: string;
  direction: 'caller' | 'function';
  text: string;
}

const transcripts = new Map<string, Line[]>();

function record(callId: string, direction: Line['direction'], text: string): void {
  if (!transcripts.has(callId)) {
    // In memory for the life of the process, so keep only the latest 20 calls.
    if (transcripts.size >= 20) transcripts.delete(transcripts.keys().next().value!);
    transcripts.set(callId, []);
  }
  transcripts.get(callId)!.push({ timestamp: new Date().toISOString(), direction, text });
}

const relay = voiceRelay({
  greeting: 'Hi! Say something and I will repeat it.',
  onConnected(call) {
    call.onSpeech((text) => {
      record(call.id, 'caller', text);
      const reply = `You said: ${text}`;
      call.send(reply);
      record(call.id, 'function', reply);
    });
  },
});

export default {
  setup: relay.setup,

  voiceWebhook: onCall({
    incoming: (call, builder) => builder.answer().dialRelay(relay),
  }),

  /** GET /transcript: lines grouped by call, newest call first. */
  async transcript() {
    const calls = [...transcripts].reverse().map(([callId, lines]) => ({ callId, lines }));
    return { statusCode: 200, body: { calls } };
  },
} satisfies VoiceFunction;
