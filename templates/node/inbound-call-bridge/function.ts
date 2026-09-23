/**
 * Inbound Call Bridge on Voice API v2.
 *
 * Ports two developers.sinch.com tutorials into one function: "Handle Inbound PSTN Calls"
 * (answer, greet, dial an agent) and "Call Forwarding" (retry a second number when the first
 * one never connects). `voiceWebhook` receives every `call.*` event the Voice service delivers
 * to the function root.
 *
 * On `call.incoming`: answer, say GREETING_TEXT, dial AGENT_NUMBER. If the agent is busy or
 * never picks up, dial FALLBACK_NUMBER; if that fails too (or none is set), say NO_ANSWER_TEXT
 * and hang up. The caller id shown to the agent is the Sinch number that was called.
 */

import { dialPhone, onCall, say } from '@sinch/functions-runtime/voice';
import type { FunctionContext, FunctionRequest } from '@sinch/functions-runtime';

const voiceWebhook = onCall({
  incoming: (call, builder, context) => {
    const agentNumber = context.config.requireVariable('AGENT_NUMBER');
    const fallbackNumber = context.config.getVariable('FALLBACK_NUMBER');
    const timeout = parseInt(context.config.getVariable('RING_TIMEOUT', '20'), 10);
    const greeting = context.config.getVariable(
      'GREETING_TEXT',
      'Thanks for calling. Please hold while we connect you.'
    )!;
    const noAnswer = say(
      context.config.getVariable(
        'NO_ANSWER_TEXT',
        'Sorry, nobody is available to take your call right now. Goodbye.'
      )!
    ).hangup();

    return builder
      .answer()
      .say(greeting)
      .dialPhone(agentNumber, {
        timeout,
        onNoAnswer: fallbackNumber
          ? dialPhone(fallbackNumber, { timeout, onNoAnswer: noAnswer })
          : noAnswer,
      });
  },

  completed: (call) => {
    console.info('Call ended', { event: call.event, callId: call.callId });
  },
  fallback: (call) => {
    console.warn('Unhandled voice event', { event: call.event, callId: call.callId });
  },
});

export default {
  voiceWebhook,

  /**
   * POST /transfer {callId, to} - move a live call to another number. The caller leaves the
   * agent and is connected to `to`; if `to` is busy or never answers, the call ends.
   */
  async transfer(context: FunctionContext, request: FunctionRequest) {
    const { callId, to } = (request.body ?? {}) as { callId?: string; to?: string };
    if (!callId || !to) {
      return { statusCode: 400, body: { error: 'callId and to are required' } };
    }

    await context.voice.transferToPhone(callId, to);
    return { statusCode: 200, body: { transferred: true, callId, to } };
  },
};
