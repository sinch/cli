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

import type { FunctionContext, FunctionRequest } from '@sinch/functions-runtime';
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
  /**
   * XAI_SIP_NUMBER, the Direct SIP number registered with xAI — only set when that number
   * differs from the Sinch number callers actually dial. Empty when unset, in which case the
   * dialled number is used instead (see `resolveAgentNumber`).
   */
  configuredNumber: string;
  /** SIP domain xAI's Direct SIP numbers are reached on. */
  domain: string;
  /** SIP port for the dial. See the port/transport note below. */
  port: string;
  /** SIP transport the dial should use — UDP, TCP or TLS. */
  transport: 'UDP' | 'TCP' | 'TLS';
  /** Hard cap on call length, in seconds — Grok bills per minute of audio. */
  maxDuration: number;
}

function loadConfig(context: FunctionContext): GrokConfig {
  const vars = createUniversalConfig(context);

  return {
    configuredNumber: vars.getVariable('XAI_SIP_NUMBER', '').trim(),
    domain: vars.getVariable('XAI_SIP_DOMAIN', 'sip.voice.x.ai'),
    // Port 5061 with transport=tls. xAI's own destination format,
    // "sip:{number}@sip.voice.x.ai;transport=tls", carries no port at all, and the one place
    // port 5060 appears in xAI's docs is unrelated (a Telnyx trunk's *inbound* FQDN setting,
    // not the port Sinch dials xAI on). 5061/TLS is what has been observed to connect; a live
    // registration reporting sipHost "8.228.120.166:5060" does not.
    port: vars.getVariable('XAI_SIP_PORT', '5061'),
    transport: vars
      .getVariable('XAI_SIP_TRANSPORT', 'TLS')
      .toUpperCase() as GrokConfig['transport'],
    maxDuration: parseInt(vars.getVariable('XAI_MAX_CALL_DURATION', '1800'), 10),
  };
}

/**
 * The number that identifies which xAI agent answers. xAI routes the INVITE by the number in
 * the SIP user part, not by agent id, so this has to be the Direct SIP number registered with
 * xAI. Most deployments register their Sinch number as-is, so `XAI_SIP_NUMBER` only needs
 * setting when the two differ; otherwise the number the caller actually dialled is the right
 * one to use.
 */
function resolveAgentNumber(grok: GrokConfig, dialledNumber: string): string {
  return grok.configuredNumber || dialledNumber;
}

/** v2 takes a full SIP URI, scheme included — the opposite of v1, whose destination.endpoint
 *  was a bare address the platform prefixed itself. */
function sipUriFor(grok: GrokConfig, agentNumber: string): string {
  return `sip:${agentNumber}@${grok.domain}:${grok.port};transport=${grok.transport.toLowerCase()}`;
}

// ─── Call payload helpers ────────────────────────────────────────────────────

/** An endpoint on the v2 `call` payload is an object, not the bare string v1 sent. A SIP
 *  endpoint's `sip.endpoint` is a full URI (`sip:user@host`), returned as-is here for use in
 *  headers and logs; see `sipUser` for pulling just the routable part out of it. */
function endpointNumber(value: unknown): string {
  if (typeof value === 'string') return value;
  if (value && typeof value === 'object') {
    const endpoint = value as { phone?: { number?: string }; sip?: { endpoint?: string } };
    return endpoint.phone?.number ?? endpoint.sip?.endpoint ?? '';
  }
  return '';
}

/**
 * Pulls the user part out of a SIP URI ("sip:1234@host" -> "1234"). A bare number, or
 * anything that isn't a `sip:`/`sips:` URI, is returned unchanged.
 *
 * Needed because the dialled number can itself already be SIP-originated (a SIP trunk
 * delivering `to` as a URI rather than a phone number); building a new SIP URI straight from
 * that value would double the scheme and host (`sip:sip:1234@host@sip.voice.x.ai`).
 */
function sipUser(value: string): string {
  const match = /^sips?:([^@;]+)/i.exec(value.trim());
  return match ? match[1] : value;
}

/**
 * A SIP user part or E.164 number safe to splice into the agent's SIP URI. `to` on an inbound
 * call can come from a SIP trunk peer outside Sinch's control, so this value is validated
 * before use rather than trusted the way a config-supplied override is — the same reasoning
 * as `asCallerId` below, applied to the destination instead of the origin.
 */
function isValidAgentNumber(value: string): boolean {
  return /^[0-9A-Za-z.+_-]{1,64}$/.test(value);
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
function bridgeToGrok(grok: GrokConfig, agentNumber: string, event: WebhookRequest): Plan {
  const { callId, from, to } = event.call as { callId?: string; from?: unknown; to?: unknown };
  const caller = endpointNumber(from);
  const dialled = endpointNumber(to);
  const sipUri = sipUriFor(grok, agentNumber);

  console.info('Bridging call to Grok', {
    callId,
    from: caller,
    to: dialled,
    agentNumber,
    sipUri,
  });

  return {
    // Names the inbound leg, which the Grok leg's endOnHangup and endOnFailure then point at.
    // The API reads callName on a response to call.incoming and nowhere else.
    callName: CALLER_LEG,
    commands: commands()
      .answer()
      .bridgeCall(BRIDGE)
      .dial(
        dialSip(sipUri, {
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

/** No agent number could be determined: XAI_SIP_NUMBER is unset and the event carried no dialled
 *  number to fall back to (an edge case — call.incoming should always have one). */
function unconfigured(): Plan {
  console.error('No agent number available — set XAI_SIP_NUMBER or check the call.incoming payload');
  return {
    commands: commands().answer().say('This service is not configured yet. Goodbye.').hangup().build(),
  };
}

export const voiceWebhook = onCall({
  incoming: (call, context) => {
    const grok = loadConfig(context);
    const dialled = sipUser(endpointNumber((call.call as { to?: unknown }).to));
    const agentNumber = resolveAgentNumber(grok, dialled);

    if (agentNumber && !isValidAgentNumber(agentNumber)) {
      console.error('Agent number has unexpected characters, refusing to bridge', { agentNumber });
      return unconfigured();
    }

    return agentNumber ? bridgeToGrok(grok, agentNumber, call) : unconfigured();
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
});

// ─── HTTP endpoints ──────────────────────────────────────────────────────────

/**
 * GET /config — reports where the agent number comes from.
 *
 * There is no call in scope here, so this can only report the configured override, not the
 * SIP URI a given call will actually dial — that depends on the dialled number when
 * XAI_SIP_NUMBER is unset. See `resolveAgentNumber`.
 *
 * Named /config, not /health: the runtime serves its own /health and registers
 * it ahead of user handlers, so a handler named `health` would never be reached.
 */
export async function config(context: FunctionContext, _request: FunctionRequest) {
  const grok = loadConfig(context);
  return {
    statusCode: 200,
    body: {
      status: 'ok',
      agentNumber: grok.configuredNumber || null,
      agentNumberSource: grok.configuredNumber ? 'XAI_SIP_NUMBER' : 'the number the caller dials',
      sipDomain: grok.domain,
      timestamp: new Date().toISOString(),
    },
  };
}
