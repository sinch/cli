/**
 * Inbound Call Bridge on Voice API v2.
 *
 * Ports two developers.sinch.com tutorials into one function: "Handle Inbound PSTN Calls"
 * (answer, greet, dial an agent) and "Call Forwarding" (retry a second number when the first
 * one never connects). `voiceWebhook` receives every `call.*` event the Voice service delivers
 * to the function root.
 *
 * Flow on `call.incoming`:
 *   1. Answer the caller and say GREETING_TEXT.
 *   2. Caller joins the "agent" bridge (created on first reference).
 *   3. Dial AGENT_NUMBER, caller id = the Sinch number that was called.
 *      - onAnswer:  the agent leg joins the "agent" bridge too - caller and agent are connected.
 *      - onBusy / onReject / onTimeout / onFailure: dial FALLBACK_NUMBER instead, into the
 *        same bridge, with its own copy of all four outcomes (SVAML has no references, so the
 *        fallback dial repeats the pattern rather than pointing back at it).
 *   4. If FALLBACK_NUMBER also never connects (or was never configured): say NO_ANSWER_TEXT
 *      and hang up the caller.
 *
 * Naming any one outcome on a `dial` detaches the service webhook from all six, so every dial
 * below names onAnswer plus all four failure outcomes explicitly - see the two-traps note in
 * the function-development-node skill.
 */

import { onCall, createUniversalConfig } from '@sinch/functions-runtime';
import { commands, type CommandBuilder } from '@sinch/functions-runtime/voice/v2';
import type {
  FunctionContext,
  FunctionRequest,
  VoiceWebhookHandler,
  WebhookRequest
} from '@sinch/functions-runtime';

const BRIDGE = 'agent';
const AGENT_LEG = 'agent';
const FALLBACK_LEG = 'fallback';

/** `call.from` / `call.to` are endpoint objects, not bare strings. */
function endpointNumber(endpoint: unknown): string {
  const phone = (endpoint as { phone?: { number?: string } } | undefined)?.phone;
  return phone?.number ?? '';
}

function noAnswer(noAnswerText: string) {
  return (c: CommandBuilder) => c.say(noAnswerText).hangup();
}

/**
 * `call.incoming` - greet the caller, bridge to an agent, fall back to a second number when
 * the agent never picks up.
 */
function handleIncoming(context: FunctionContext, event: WebhookRequest) {
  const config = createUniversalConfig(context);
  const agentNumber = config.requireVariable('AGENT_NUMBER');
  const fallbackNumber = config.getVariable('FALLBACK_NUMBER');
  const ringTimeout = parseInt(config.getVariable('RING_TIMEOUT', '20') ?? '20', 10);
  const greetingText = config.getVariable(
    'GREETING_TEXT',
    'Thanks for calling. Please hold while we connect you.'
  )!;
  const noAnswerText = config.getVariable(
    'NO_ANSWER_TEXT',
    'Sorry, nobody is available to take your call right now. Goodbye.'
  )!;

  const sinchNumber = endpointNumber(event.call.to);
  const giveUp = noAnswer(noAnswerText);

  // Same shape for both dials: connect on answer, give up (or move on) on everything else.
  const fallbackFlow = (c: CommandBuilder) =>
    c.dial(fallbackNumber ?? '', {
      callName: FALLBACK_LEG,
      from: sinchNumber,
      timeout: ringTimeout,
      onAnswer: (leg) => leg.bridgeCall(BRIDGE),
      onBusy: giveUp,
      onReject: giveUp,
      onTimeout: giveUp,
      onFailure: giveUp
    });

  // No fallback configured: the agent's four failure outcomes go straight to NO_ANSWER_TEXT.
  const onAgentFailure = fallbackNumber ? fallbackFlow : giveUp;

  return commands()
    .answer()
    .say(greetingText)
    .bridgeCall(BRIDGE)
    .dial(agentNumber, {
      callName: AGENT_LEG,
      from: sinchNumber,
      timeout: ringTimeout,
      onAnswer: (leg) => leg.bridgeCall(BRIDGE),
      onBusy: onAgentFailure,
      onReject: onAgentFailure,
      onTimeout: onAgentFailure,
      onFailure: onAgentFailure
    })
    .build();
}

/**
 * Voice API v2 webhook - every `call.*` event lands here. Built per request so `incoming`
 * closes over the context it needs to read config.
 */
const voiceWebhook: VoiceWebhookHandler = (context, event) =>
  onCall({
    incoming: (e) => handleIncoming(context, e),
    completed: (e) => {
      console.info('Call ended', { event: e.event, callId: e.call.callId });
    },
    fallback: (e) => {
      console.warn('Unhandled voice event', { event: e.event, callId: e.call?.callId });
    }
  })(context, event);

export default {
  voiceWebhook,

  /**
   * POST /transfer {callId, to} - move a live call to another number.
   *
   * Uses the runtime's `client.transfer` helper: it dials `to` into the call's existing
   * "agent" bridge without disturbing whoever else is already on it, and ends `to`'s leg
   * itself if it never connects (busy, rejected, timed out, failed) so nobody is left on a
   * live, billed call listening to nothing.
   */
  async transfer(context: FunctionContext, request: FunctionRequest) {
    const { callId, to } = (request.body ?? {}) as { callId?: string; to?: string };

    if (!callId || !to) {
      return {
        statusCode: 400,
        body: { error: 'callId and to are required' }
      };
    }

    await context.voice.transfer({ callId }, to, { bridgeName: BRIDGE });

    return {
      statusCode: 200,
      body: { transferred: true, callId, to }
    };
  }
};
