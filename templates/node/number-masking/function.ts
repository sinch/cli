/**
 * Number Masking Template
 *
 * Enables anonymous communication between two parties through a Sinch number.
 * When A calls the Sinch number, they get connected to B (and vice versa),
 * without either party knowing the other's real phone number.
 *
 * Voice API v2:
 * Every `call.*` event raised by the service in VOICE_SERVICE_ID arrives at the single
 * `voiceWebhook` export. `call.incoming` looks the session up and bridges the two parties,
 * `call.hangup` and `call.failed` log the end of the call. Teardown is arranged both ways in
 * the plan itself, so whichever party hangs up first, the other leg ends with it.
 *
 * Custom API Endpoints:
 * - POST /mask - Create a masking session between two numbers
 * - GET /getMask - Get session status
 * - DELETE /deleteMask - Delete a masking session
 *
 * Authentication:
 * The `auth` export below protects custom API endpoints with HTTP Basic Auth,
 * validated against your project's API key and secret. `voiceWebhook` is NOT listed:
 * the Voice Platform signs those events and the runtime verifies that signature itself.
 *
 * To call protected endpoints:
 *   curl -u YOUR_API_KEY:YOUR_API_SECRET https://your-function-url/mask
 */

import type {
  VoiceFunction,
  FunctionContext,
  FunctionRequest,
  VoiceWebhookHandler,
  WebhookRequest,
} from '@sinch/functions-runtime';
import { onCall, createUniversalConfig } from '@sinch/functions-runtime';
import { commands } from '@sinch/functions-runtime/voice/v2';

// Protect custom API endpoints with Basic Auth (API key + secret)
// `voiceWebhook` is intentionally NOT listed — it stays public
export const auth: string[] = ['mask', 'deleteMask', 'getMask', 'default']; // 'default' included to prevent unauthenticated endpoint discovery

// Session data stored in cache
interface MaskingSession {
  to: string;
  from: string;
  createdAt: string;
  expiresAt: string;
  callCount: number;
  lastCallAt?: string;
  status: 'active' | 'expired';
  metadata: Record<string, unknown>;
}

// Configuration constants
const DEFAULT_SESSION_DURATION = parseInt(process.env.DEFAULT_SESSION_DURATION_MINUTES || '240'); // 4 hours
const MAX_SESSION_DURATION = parseInt(process.env.MAX_SESSION_DURATION_MINUTES || '1440'); // 24 hours

// Both legs are named so the dialled leg can end the inbound one when it drops or never answers
const ORIGIN_LEG = 'origin';
const DESTINATION_LEG = 'destination';
const BRIDGE = 'bridge';
const MAX_CALL_SECONDS = 3600;

/**
 * Helper: Create directional cache key
 * Format: caller:sinchNumber (without + prefix)
 */
function getDirectionalCacheKey(caller: string, sinchNumber: string): string {
  const normalize = (num: string) => num ? num.replace(/\+/g, '') : '';
  return `${normalize(caller)}:${normalize(sinchNumber)}`;
}

/**
 * Helper: Calculate remaining TTL in seconds
 */
function getTTLSeconds(session: MaskingSession): number {
  const expiresAt = new Date(session.expiresAt).getTime();
  const now = Date.now();
  return Math.max(0, Math.floor((expiresAt - now) / 1000));
}

/**
 * Helper: Play session expired message and hangup
 */
function playSessionExpired() {
  return commands()
    .answer()
    .say('This connection has expired. Please contact the other party directly or create a new connection.')
    .hangup()
    .build();
}

/**
 * Helper: Read the number out of a v2 endpoint
 * `call.from` and `call.to` are endpoint objects, not bare strings
 */
function endpointNumber(endpoint: unknown): string {
  const phone = (endpoint as { phone?: { number?: string } } | undefined)?.phone;
  return phone?.number ?? '';
}

/**
 * call.incoming - a party dialled the Sinch number
 * Looks the session up and bridges the call to the other party, presenting the Sinch
 * number as the caller id so neither party learns the other's number.
 */
async function routeMaskedCall(context: FunctionContext, event: WebhookRequest) {
  const config = createUniversalConfig(context);
  const caller = endpointNumber(event.call.from);
  const calledNumber =
    endpointNumber(event.call.to) || config.getVariable('SINCH_NUMBER', '+15558881234');
  const cacheKey = getDirectionalCacheKey(caller, calledNumber);

  console.info('Number masking call received', {
    from: caller,
    to: calledNumber,
    callId: event.call.callId
  });

  // Look up session using caller:sinchNumber key
  const session = await context.cache.get<MaskingSession>(cacheKey);

  if (!session) {
    console.warn('No session found', { caller, sinchNumber: calledNumber });
    return playSessionExpired();
  }

  // Check if session is expired
  if (Date.now() > new Date(session.expiresAt).getTime()) {
    console.info('Session expired, cleaning up', { from: caller, to: session.to });
    await context.cache.delete(cacheKey);
    return playSessionExpired();
  }

  console.info('Routing call', { from: caller, to: session.to });

  // Update session stats
  session.callCount = (session.callCount || 0) + 1;
  session.lastCallAt = new Date().toISOString();
  await context.cache.set(cacheKey, session, getTTLSeconds(session));

  // Answer the caller onto a bridge, then dial the other party into the same bridge
  return {
    commands: commands()
      .answer()
      .bridgeCall(BRIDGE)
      .dial(session.to, {
        callName: DESTINATION_LEG,
        from: calledNumber, // the Sinch number, so the far party never sees the caller
        maxDuration: MAX_CALL_SECONDS,
        timeout: 30, // 30 second connect timeout
        onAnswer: (leg) => leg.bridgeCall(BRIDGE),
        // Naming any outcome detaches the service webhook from all six, so the two that
        // decide this call's fate are named here. Without them a busy or unanswered party
        // would leave the caller on a bridge with nothing on the other side.
        endOnHangup: ORIGIN_LEG,
        endOnFailure: ORIGIN_LEG
      })
      .build(),
    callName: ORIGIN_LEG, // what endOnHangup and endOnFailure above point at
    // The other direction. endOnHangup only ends the caller when the dialled party drops;
    // when the caller drops first the dialled leg would sit answered and billed on an empty
    // bridge until maxDuration, so the call-level onHangup ends it.
    onHangup: commands().hangup(DESTINATION_LEG).build()
  };
}

/**
 * Voice API v2 webhook - every `call.*` event lands here
 * The handlers are built per request so they close over the context, which is what
 * gives `call.incoming` the cache the masking session lives in.
 */
const voiceWebhook: VoiceWebhookHandler = (context, event) =>
  onCall({
    incoming: (e) => routeMaskedCall(context, e),
    completed: (e) => {
      // No cleanup needed - TTL handles session expiration.
      // The plan's own `events` block can detach the service webhook from the origin leg's
      // `call.hangup`, so this may only be reached for the dialled leg.
      console.info('Masked call ended', { event: e.event, callId: e.call.callId });
    }
  })(context, event);

export default {
  voiceWebhook,

  /**
   * POST /mask - Create masking session with bidirectional cache entries
   */
  async mask(context: FunctionContext, request: FunctionRequest) {
    const config = createUniversalConfig(context);
    const sinchNumber = config.getVariable('SINCH_NUMBER', '+15558881234');

    const { numberA, numberB, sessionDurationMinutes, metadata } = request.body as {
      numberA?: string;
      numberB?: string;
      sessionDurationMinutes?: number;
      metadata?: Record<string, unknown>;
    };

    // Validation
    if (!numberA || !numberB) {
      return {
        statusCode: 400,
        body: { error: 'numberA and numberB are required' }
      };
    }

    if (numberA === numberB) {
      return {
        statusCode: 400,
        body: { error: 'numberA and numberB cannot be the same' }
      };
    }

    const duration = Math.min(sessionDurationMinutes || DEFAULT_SESSION_DURATION, MAX_SESSION_DURATION);
    const expiresAt = new Date(Date.now() + (duration * 60 * 1000));
    const ttlSeconds = duration * 60;

    // Create two sessions: A->B and B->A
    const sessionA: MaskingSession = {
      to: numberB,
      from: numberA,
      createdAt: new Date().toISOString(),
      expiresAt: expiresAt.toISOString(),
      callCount: 0,
      status: 'active',
      metadata: metadata || {}
    };

    const sessionB: MaskingSession = {
      to: numberA,
      from: numberB,
      createdAt: new Date().toISOString(),
      expiresAt: expiresAt.toISOString(),
      callCount: 0,
      status: 'active',
      metadata: metadata || {}
    };

    // Store both directions
    const keyA = getDirectionalCacheKey(numberA, sinchNumber);
    const keyB = getDirectionalCacheKey(numberB, sinchNumber);

    await context.cache.set(keyA, sessionA, ttlSeconds);
    await context.cache.set(keyB, sessionB, ttlSeconds);

    console.info('Masking session created', {
      numberA,
      numberB,
      duration,
      sinchNumber
    });

    return {
      statusCode: 201,
      body: {
        numberA,
        numberB,
        sinchNumber,
        expiresAt: sessionA.expiresAt,
        status: 'active'
      }
    };
  },

  /**
   * DELETE /deleteMask?numberA={numberA}&numberB={numberB} - Delete masking session
   */
  async deleteMask(context: FunctionContext, request: FunctionRequest) {
    const config = createUniversalConfig(context);
    const sinchNumber = config.getVariable('SINCH_NUMBER', '+15558881234');

    const { numberA, numberB } = request.params as { numberA?: string; numberB?: string };

    if (!numberA || !numberB) {
      return {
        statusCode: 400,
        body: { error: 'numberA and numberB are required' }
      };
    }

    const keyA = getDirectionalCacheKey(numberA, sinchNumber);
    const keyB = getDirectionalCacheKey(numberB, sinchNumber);

    // Delete both directions
    await context.cache.delete(keyA);
    await context.cache.delete(keyB);

    console.info('Masking session deleted', { numberA, numberB });

    return {
      statusCode: 200,
      body: {
        numberA,
        numberB,
        status: 'deleted',
        deletedAt: new Date().toISOString()
      }
    };
  },

  /**
   * GET /getMask?numberA={numberA}&numberB={numberB} - Get session status
   */
  async getMask(context: FunctionContext, request: FunctionRequest) {
    const config = createUniversalConfig(context);
    const sinchNumber = config.getVariable('SINCH_NUMBER', '+15558881234');

    const { numberA, numberB } = request.params as { numberA?: string; numberB?: string };

    if (!numberA || !numberB) {
      return {
        statusCode: 400,
        body: { error: 'numberA and numberB are required' }
      };
    }

    const keyA = getDirectionalCacheKey(numberA, sinchNumber);
    const session = await context.cache.get<MaskingSession>(keyA);

    if (!session) {
      return {
        statusCode: 404,
        body: { error: 'Session not found' }
      };
    }

    // Check if expired
    if (Date.now() > new Date(session.expiresAt).getTime()) {
      const keyB = getDirectionalCacheKey(numberB, sinchNumber);
      await context.cache.delete(keyA);
      await context.cache.delete(keyB);
      return {
        statusCode: 404,
        body: { error: 'Session expired' }
      };
    }

    return {
      statusCode: 200,
      body: {
        numberA,
        numberB,
        sinchNumber,
        status: session.status,
        createdAt: session.createdAt,
        expiresAt: session.expiresAt,
        callCount: session.callCount || 0,
        lastCallAt: session.lastCallAt || null
      }
    };
  },

  /**
   * Default HTTP endpoint handler
   * Called when no specific function name is determined from the request path
   */
  async default(context: FunctionContext, request: FunctionRequest) {
    const config = createUniversalConfig(context);
    const companyName = config.getVariable('COMPANY_NAME', 'Sinch');

    return {
      statusCode: 200,
      headers: {
        'Content-Type': 'application/json'
      },
      body: {
        message: `Welcome to ${companyName} Number Masking API`,
        timestamp: new Date().toISOString(),
        requestId: context.requestId,
        method: request.method,
        path: request.path,
        availableEndpoints: {
          voice: {
            voiceWebhook: 'POST / - Voice API v2 call.* events, routes call.incoming to the masked party'
          },
          api: {
            mask: 'POST /mask - Create a number masking session',
            getMask: 'GET /getMask?numberA=X&numberB=Y - Get session status',
            deleteMask: 'DELETE /deleteMask?numberA=X&numberB=Y - Delete session'
          }
        }
      }
    };
  }
} satisfies VoiceFunction;
