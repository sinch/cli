/**
 * Grok Voice Agent (xAI) — inbound SIP bridge
 *
 * A caller dials your Sinch number; Sinch hands the leg straight to an xAI Grok
 * voice agent over SIP, and Grok runs the whole conversation.
 *
 *   PSTN caller → Sinch number → call.incoming → dial SIP → Grok agent
 *
 * The agent itself — prompt, voice, tools, languages — is configured in the xAI
 * console and attached to a "Direct SIP" phone number there. This function only
 * decides which calls reach it and what context travels with them.
 *
 * Transfers to a human are the agent's job, not this function's: the xAI agent
 * calls its own transfer tool and xAI issues the SIP REFER. See README.md
 * ("Transfers").
 *
 * Inbound only. xAI publishes no API for originating a call, and its SIP support
 * is documented purely as inbound trunking; the two endpoints it exposes for a
 * live call both need a call id that exists only once a call has arrived.
 * See README.md ("Outbound calls") for what that rules out.
 */

import type { FunctionContext, FunctionRequest, VoiceWebhookHandler } from '@sinch/functions-runtime';
import { createUniversalConfig, onCall } from '@sinch/functions-runtime';
import { commands, dialSip, type Plan, type WebhookRequest } from '@sinch/functions-runtime/voice/v2';

// REST endpoints are authenticated. The voice webhook is not listed: the Voice Platform signs
// every v2 event, and the runtime verifies that signature once VOICE_SERVICE_SECRET is set.
// 'default' is included to prevent unauthenticated endpoint discovery.
export const auth: string[] = ['config', 'default'];

// xAI bills $0.05 per minute of audio, separately from your Sinch PSTN leg.
const XAI_AUDIO_USD_PER_MINUTE = 0.05;

/** Bridge both legs join. Bridge names resolve within a session, so this one cannot collide. */
const BRIDGE = 'bridge';

/** Name given to the inbound leg — what the Grok leg ends when it goes away. */
const CALLER_LEG = 'origin';

/** Name given to the leg dialled to xAI. */
const GROK_LEG = 'grok';

// ─── Configuration ───────────────────────────────────────────────────────────

interface GrokConfig {
  /** SIP URI of the Grok agent, e.g. sip:+15551234567@sip.voice.x.ai:5061;transport=tls */
  sipUri: string;
  /** SIP transport the dial should use — UDP, TCP or TLS. */
  transport: 'UDP' | 'TCP' | 'TLS';
  /** Hard cap on call length, in seconds — Grok bills per minute of audio. */
  maxDuration: number;
}

function loadConfig(context: FunctionContext): GrokConfig {
  const vars = createUniversalConfig(context);

  // The user part is the Direct SIP phone number registered with xAI, not an agent id —
  // xAI routes the INVITE to whichever agent is attached to that number.
  const number = vars.getVariable('XAI_SIP_NUMBER', '');
  const domain = vars.getVariable('XAI_SIP_DOMAIN', 'sip.voice.x.ai');

  // Port 5061 with transport=tls. xAI's docs show ";transport=tls" without a port, and a live
  // registration reports sipHost "8.228.120.166:5060"; 5061/TLS is what actually connects.
  const port = vars.getVariable('XAI_SIP_PORT', '5061');
  const transport = vars
    .getVariable('XAI_SIP_TRANSPORT', 'TLS')
    .toUpperCase() as GrokConfig['transport'];

  // v2 takes a full SIP URI, scheme included. That is the opposite of v1, whose
  // destination.endpoint was a bare address the platform prefixed itself.
  return {
    sipUri: number ? `sip:${number}@${domain}:${port};transport=${transport.toLowerCase()}` : '',
    transport,
    maxDuration: parseInt(vars.getVariable('XAI_MAX_CALL_DURATION', '1800'), 10),
  };
}

// ─── Call payload helpers ────────────────────────────────────────────────────

/** An endpoint on the v2 `call` payload is an object, not the bare string v1 sent. */
function endpointNumber(value: unknown): string {
  if (typeof value === 'string') return value;
  if (value && typeof value === 'object') {
    const endpoint = value as { phone?: { number?: string }; sip?: { endpoint?: string } };
    return endpoint.phone?.number ?? endpoint.sip?.endpoint ?? '';
  }
  return '';
}

/** E.164 only — a withheld or malformed caller id is not something `from` will accept. */
function asCallerId(value: string): string | undefined {
  return /^\+\d{6,15}$/.test(value) ? value : undefined;
}

// ─── Voice webhook ───────────────────────────────────────────────────────────

/**
 * A PSTN caller reached your Sinch number. Answer, join a bridge, dial Grok into it.
 *
 * Custom SIP headers ride along with the INVITE and show up in xAI's
 * `realtime.call.incoming` webhook as `sip_headers`, which is how you give the
 * agent per-call context (who called, which Sinch call this is) without an API
 * round trip.
 */
function bridgeToGrok(grok: GrokConfig, event: WebhookRequest): Plan {
  const { callId, from, to } = event.call as { callId?: string; from?: unknown; to?: unknown };
  const caller = endpointNumber(from);
  const dialled = endpointNumber(to);

  console.info('Bridging call to Grok', {
    callId,
    from: caller,
    to: dialled,
    sipUri: grok.sipUri,
  });

  return {
    // Names the inbound leg, which the Grok leg's endOnHangup and endOnFailure then point at.
    // The API reads callName on a response to call.incoming and nowhere else.
    callName: CALLER_LEG,
    commands: commands()
      .answer()
      .bridgeCall(BRIDGE)
      .dial(
        dialSip(grok.sipUri, {
          transport: grok.transport,
          headers: {
            'X-Sinch-Call-Id': callId ?? '',
            'X-Caller-Number': caller,
            'X-Dialed-Number': dialled,
          },
        }),
        {
          callName: GROK_LEG,
          from: asCallerId(caller),
          maxDuration: grok.maxDuration,
          onAnswer: (c) => c.bridgeCall(BRIDGE),
          // The caller is already on the bridge, so every way the Grok leg can end has to end
          // theirs too — otherwise they sit in silence until maxDuration.
          endOnHangup: CALLER_LEG,
          endOnFailure: CALLER_LEG,
        }
      )
      .build(),
    // The other direction. Teardown does not cascade in v2: endOnHangup above only covers the
    // Grok side going away. When the CALLER hangs up nothing ends the SIP leg, so it stays up
    // against sip.voice.x.ai until maxDuration with xAI billing audio into an empty bridge.
    onHangup: commands().hangup(GROK_LEG).build(),
  };
}

function unconfigured(): Plan {
  console.error('XAI_SIP_NUMBER is not set — cannot reach the Grok agent');
  return {
    commands: commands().answer().say('This service is not configured yet. Goodbye.').hangup().build(),
  };
}

export const voiceWebhook: VoiceWebhookHandler = (context, event) =>
  onCall({
    incoming: (call) => {
      const grok = loadConfig(context);
      return grok.sipUri ? bridgeToGrok(grok, call) : unconfigured();
    },

    /**
     * The call ended. Log duration and what Grok's share of it cost.
     *
     * Naming `onHangup` on the bridged plan detaches the service webhook from that outcome, so
     * a bridged call may end without reaching here. This still covers the unconfigured path,
     * which returns no events block.
     */
    completed: (ended) => {
      const call = ended.call as {
        callId?: string;
        callDurationSeconds?: number;
        duration?: number;
      };
      // Neither runtime models the hangup payload. `callDurationSeconds` is what the v2 REST
      // call resource carries, so read that first and fall back to `duration`.
      const seconds =
        typeof call.callDurationSeconds === 'number'
          ? call.callDurationSeconds
          : typeof call.duration === 'number'
            ? call.duration
            : undefined;

      if (seconds === undefined) {
        console.warn('No call duration on the hangup payload — cost not estimated', {
          callId: call.callId,
          keys: Object.keys(ended.call ?? {}),
        });
      }

      console.info('Call ended', {
        callId: call.callId,
        event: ended.event,
        durationSeconds: seconds,
        estimatedGrokCostUsd:
          seconds !== undefined ? ((seconds / 60) * XAI_AUDIO_USD_PER_MINUTE).toFixed(4) : undefined,
      });
    },
  })(context, event);

// ─── HTTP endpoints ──────────────────────────────────────────────────────────

/**
 * GET /config — confirms the agent SIP URI is resolvable from config.
 *
 * Named /config, not /health: the runtime serves its own /health and registers
 * it ahead of user handlers, so a handler named `health` would never be reached.
 */
export async function config(context: FunctionContext, _request: FunctionRequest) {
  const { sipUri } = loadConfig(context);
  return {
    statusCode: 200,
    body: {
      status: sipUri ? 'ok' : 'unconfigured',
      agentSipUri: sipUri || null,
      timestamp: new Date().toISOString(),
    },
  };
}
