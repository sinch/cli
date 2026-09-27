/**
 * Number Masking: connects two callers through a Sinch number so neither sees the other's real
 * number.
 *
 * `voiceWebhook` receives every `call.*` event: `call.incoming` looks up the session and bridges
 * the two parties. Teardown is arranged both ways in the dial itself, so whichever side hangs up
 * first ends the call for both.
 *
 * `POST /mask`, `DELETE /deleteMask` manage sessions and are Basic Auth protected (see `auth`
 * below); `voiceWebhook` is not — the Voice Platform signs those events and the runtime verifies
 * that signature itself.
 */

import type { VoiceFunction, FunctionContext, FunctionRequest } from '@sinch/functions-runtime';
import { endpointNumber, onCall } from '@sinch/functions-runtime/voice';

// 'default' is included to prevent unauthenticated endpoint discovery.
export const auth: string[] = ['mask', 'deleteMask', 'default'];

const SESSION_SECONDS = 4 * 60 * 60;
const MAX_CALL_SECONDS = 3600;
const EXPIRED_TEXT =
  'This connection has expired. Please contact the other party directly or create a new connection.';

/** Cache key: mask:caller:sinchNumber, digits only (no `+`). Lets `keys('mask:*')` list sessions. */
function maskKey(caller: string, sinchNumber: string): string {
  return `mask:${caller.replace(/\+/g, '')}:${sinchNumber.replace(/\+/g, '')}`;
}

const voiceWebhook = onCall({
  incoming: async (call, builder, context) => {
    const caller = endpointNumber(call.from);
    const sinchNumber = endpointNumber(call.to);

    console.info('Number masking call received', { from: caller, to: sinchNumber, callId: call.callId });

    const other = await context.cache.get<string>(maskKey(caller, sinchNumber));
    if (!other) {
      console.warn('No active session', { caller, sinchNumber });
      return builder.answer().say(EXPIRED_TEXT).hangup();
    }

    console.info('Routing call', { from: caller, to: other });
    return builder.answer().dialPhone(other, {
      from: sinchNumber, // the whole point: the far party sees the Sinch number, never the caller's
      timeout: 30,
      maxDuration: MAX_CALL_SECONDS,
    });
  },
});

export default {
  voiceWebhook,

  /**
   * POST /mask - Create masking session with bidirectional cache entries
   */
  async mask(context: FunctionContext, request: FunctionRequest) {
    const { numberA, numberB, sinchNumber: given } = request.body as {
      numberA?: string;
      numberB?: string;
      sinchNumber?: string;
    };
    // The function's own number (set on deploy) unless the caller names another one.
    const sinchNumber = given || context.config.getVariable('SINCH_NUMBER');

    if (!numberA || !numberB || !sinchNumber) {
      return {
        statusCode: 400,
        body: { error: 'numberA and numberB are required, and sinchNumber when SINCH_NUMBER is not set' }
      };
    }

    if (numberA === numberB) {
      return {
        statusCode: 400,
        body: { error: 'numberA and numberB cannot be the same' }
      };
    }

    const expiresAt = new Date(Date.now() + SESSION_SECONDS * 1000).toISOString();

    await context.cache.set(maskKey(numberA, sinchNumber), numberB, SESSION_SECONDS);
    await context.cache.set(maskKey(numberB, sinchNumber), numberA, SESSION_SECONDS);

    console.info('Masking session created', { numberA, numberB, sinchNumber });

    return {
      statusCode: 201,
      body: { numberA, numberB, sinchNumber, expiresAt }
    };
  },

  /**
   * DELETE /deleteMask?numberA={numberA}&numberB={numberB} - Delete masking session
   */
  async deleteMask(context: FunctionContext, request: FunctionRequest) {
    const { numberA, numberB, sinchNumber: given } = request.params as {
      numberA?: string;
      numberB?: string;
      sinchNumber?: string;
    };
    const sinchNumber = given || context.config.getVariable('SINCH_NUMBER');

    if (!numberA || !numberB || !sinchNumber) {
      return {
        statusCode: 400,
        body: { error: 'numberA and numberB are required, and sinchNumber when SINCH_NUMBER is not set' }
      };
    }

    await context.cache.delete(maskKey(numberA, sinchNumber));
    await context.cache.delete(maskKey(numberB, sinchNumber));

    console.info('Masking session deleted', { numberA, numberB });

    return {
      statusCode: 200,
      body: { numberA, numberB, status: 'deleted', deletedAt: new Date().toISOString() }
    };
  },

  /** API index — lists active sessions. */
  async default(context: FunctionContext) {
    const keys = await context.cache.keys('mask:*');
    const values = await context.cache.getMany<string>(keys);

    const sessions = keys.map((key) => {
      const [, caller, sinchNumber] = key.split(':');
      return { caller, sinchNumber, connectsTo: values[key] };
    });

    return { statusCode: 200, body: { sessions } };
  }
} satisfies VoiceFunction;
