import type { FunctionContext, FunctionRequest, FunctionResponse } from '@sinch/functions-runtime';

export const auth: string[] = ['config'];

const REPLY_CACHE_KEY = 'autoresponder:reply';
const DEFAULT_REPLY = 'Thanks for texting! This number uses an automated response.';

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
  const body = request.body as Record<string, unknown>;

  const message = body?.message as Record<string, unknown> | undefined;
  const contactMessage = message?.contact_message as Record<string, unknown> | undefined;
  const inboundText = (contactMessage?.text_message as Record<string, unknown>)?.text as string | undefined;
  const contactId = body?.contact_id as string | undefined;

  if (!contactId || !inboundText) {
    // Not an inbound message event (e.g. delivery receipt) — acknowledge and ignore
    return { statusCode: 200, body: { ok: true } };
  }

  console.info('Inbound SMS', { contactId, textLength: inboundText.length });

  const replyText = (await context.cache.get<string>(REPLY_CACHE_KEY)) ?? DEFAULT_REPLY;

  await context.conversation!.messages.send({
    sendMessageRequestBody: {
      app_id: context.config.requireVariable('CONVERSATION_APP_ID'),
      recipient: { contact_id: contactId },
      message: { text_message: { text: replyText } },
    },
  });

  console.info('Auto-reply sent', { contactId });

  return { statusCode: 200, body: { ok: true } };
}
