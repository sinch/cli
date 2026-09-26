import {
  getContactId, getIdentity, getText, textReply,
  type FunctionContext, type FunctionRequest, type FunctionResponse, type MessageInboundEvent,
} from '@sinch/functions-runtime';

export const auth: string[] = ['config'];

const REPLY_CACHE_KEY = 'autoresponder:reply';
const DEFAULT_REPLY = 'Thanks for reaching out! This number uses an automated response.';

export async function config(
  context: FunctionContext,
  request: FunctionRequest
): Promise<FunctionResponse> {
  if (request.method === 'GET') {
    const reply = (await context.cache.get<string>(REPLY_CACHE_KEY)) ?? DEFAULT_REPLY;
    return { statusCode: 200, body: { reply } };
  }

  if (request.method === 'POST') {
    const { reply } = request.body as { reply?: string };
    if (!reply || typeof reply !== 'string' || !reply.trim()) {
      return { statusCode: 400, body: { error: 'reply is required' } };
    }
    if (reply.length > 320) {
      return { statusCode: 400, body: { error: 'reply must be 320 characters or fewer' } };
    }
    await context.cache.set(REPLY_CACHE_KEY, reply.trim(), 86400 * 30); // 30 days
    return { statusCode: 200, body: { ok: true, reply: reply.trim() } };
  }

  return { statusCode: 405, body: { error: 'Method not allowed' } };
}

export async function conversationWebhook(
  context: FunctionContext,
  request: FunctionRequest
): Promise<FunctionResponse> {
  // Note: For production use, verify the Sinch webhook signature.
  // See: https://developers.sinch.com/docs/conversation/callbacks/#validating-callbacks
  const event = request.body as MessageInboundEvent;

  const inboundText = getText(event);
  // Apps in DISPATCH mode carry no contact_id on inbound events — the channel identity
  // (phone number, PSID, etc.) is the one field guaranteed present, so guard on that instead.
  const identity = getIdentity(event);
  const contactId = getContactId(event);

  if (!inboundText || !identity) {
    // Not an inbound message event (e.g. delivery receipt) — acknowledge and ignore
    console.info('Ignoring non-message event', { contactId, identity });
    return { statusCode: 200, body: { ok: true } };
  }

  console.info('Inbound message', { contactId: contactId ?? identity, textLength: inboundText.length });

  const replyText = (await context.cache.get<string>(REPLY_CACHE_KEY)) ?? DEFAULT_REPLY;
  const fromNumber = context.config.getVariable('FROM_NUMBER') ?? undefined;

  // textReply() replies on whichever channel the message came in on (SMS or RCS),
  // setting SMS_SENDER from FROM_NUMBER only when the reply goes out over SMS.
  await context.conversation!.messages.send({
    sendMessageRequestBody: textReply(event, replyText, fromNumber),
  });

  console.info('Auto-reply sent', { contactId: contactId ?? identity });

  return { statusCode: 200, body: { ok: true } };
}
