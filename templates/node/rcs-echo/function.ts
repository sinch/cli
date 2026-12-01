import {
  getContactId, getIdentity, getText, textReply,
  type FunctionContext, type FunctionRequest, type FunctionResponse, type MessageInboundEvent,
} from '@sinch/functions-runtime';

const PREFIX = 'You said: ';

export async function conversationWebhook(
  context: FunctionContext,
  request: FunctionRequest
): Promise<FunctionResponse> {
  // Note: For production use, verify the Sinch webhook signature.
  // See: https://developers.sinch.com/docs/conversation/callbacks/#validating-callbacks
  const event = request.body as MessageInboundEvent;

  // Only answer events for this app, so a forged request cannot send through it
  if (event.app_id !== context.config.getVariable('CONVERSATION_APP_ID')) {
    console.warn('Ignoring event for another app');
    return { statusCode: 200, body: { ok: true } };
  }

  const inboundText = getText(event);
  const identity = getIdentity(event);

  if (!inboundText || !identity) {
    // Not an inbound text message (e.g. delivery receipt): acknowledge and ignore
    console.info('Ignoring non-message event', { contactId: getContactId(event) });
    return { statusCode: 200, body: { ok: true } };
  }

  // textReply() answers on whichever channel the message came in on
  await context.conversation!.messages.send({
    sendMessageRequestBody: textReply(event, `${PREFIX}${inboundText}`),
  });

  console.info('Echo sent', { contactId: getContactId(event), textLength: inboundText.length });

  return { statusCode: 200, body: { ok: true } };
}
