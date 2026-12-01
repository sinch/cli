import {
  getContactId, getIdentity, getText, textReply,
  type FunctionContext, type FunctionRequest, type FunctionResponse, type MessageInboundEvent,
} from '@sinch/functions-runtime';

/** RCS appointment reminders with an OpenAI chatbot answering replies. */

export const auth: string[] = ['sendReminder', 'contacts', 'default'];

/**
 * How long a message id is remembered so a redelivery is ignored, and how long a conversation's
 * last OpenAI response id is kept. The Conversation API gives no maximum retry window.
 */
const TTL_SECONDS = 86400;

// POST /webhook/conversation — inbound Conversation API message → OpenAI → reply
export async function conversationWebhook(
  context: FunctionContext,
  request: FunctionRequest
): Promise<FunctionResponse> {
  const event = request.body as MessageInboundEvent;

  const userText = getText(event);
  // Apps in DISPATCH mode carry no contact_id on inbound events — the channel identity
  // (phone number, PSID, etc.) is the one field guaranteed present, so guard on that instead.
  const identity = getIdentity(event);
  const contactId = getContactId(event);

  if (!userText || !identity) {
    console.info('Ignoring non-message event', { contactId, identity });
    return { statusCode: 200, body: {} };
  }

  // The Conversation API retries a callback on timeouts and errors, so the same message can
  // arrive twice. Mark it before any OpenAI or send call, so a retry that lands while the first
  // delivery is still waiting on OpenAI is dropped too. has-then-set is not atomic: two
  // deliveries milliseconds apart can both pass.
  const messageId = event.message?.id;
  if (messageId) {
    const seenKey = `conversation:seen:${messageId}`;
    if (await context.cache.has(seenKey)) {
      console.info('Ignoring duplicate delivery', { messageId });
      return { statusCode: 200, body: {} };
    }

    await context.cache.set(seenKey, '1', TTL_SECONDS);
  }

  const cacheId = contactId ?? identity;

  try {
    const cacheKey = `openai:response:${cacheId}`;
    const previousResponseId = await context.cache.get<string>(cacheKey);

    const systemPrompt = context.config.getVariable(
      'SYSTEM_PROMPT',
      'You are a helpful assistant. Be concise and friendly.'
    );
    const model = context.config.getVariable('OPENAI_MODEL', 'gpt-6-luna');
    const apiKey = context.config.getSecret('OPENAI_API_KEY');

    const openaiBody: Record<string, unknown> = {
      model,
      input: previousResponseId ? userText : `[System: ${systemPrompt}]\n\nUser: ${userText}`,
    };
    if (previousResponseId) {
      openaiBody.previous_response_id = previousResponseId;
    }

    const res = await fetch('https://api.openai.com/v1/responses', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Authorization: `Bearer ${apiKey}`,
      },
      body: JSON.stringify(openaiBody),
    });

    if (!res.ok && previousResponseId) {
      // A refused id (expired, or from another model), a 429 or a 5xx: clear the stored id so the
      // next message starts a fresh thread instead of failing the same way forever.
      await context.cache
        .delete(cacheKey)
        .catch((err) => console.warn('Failed to clear the stored OpenAI response id', err));
    }

    const data = (await res.json()) as any;
    const aiResponse =
      data.output?.[0]?.content?.[0]?.text || 'Sorry, I could not generate a response.';

    if (data.id) {
      await context.cache.set(cacheKey, data.id, TTL_SECONDS);
    }

    await context.conversation!.messages.send({ sendMessageRequestBody: textReply(event, aiResponse) });

    return { statusCode: 200, body: { status: 'ok' } };
  } catch (err: any) {
    console.error(`Error processing message from ${cacheId}:`, err);
    return { statusCode: 200, body: { status: 'error', message: err.message } };
  }
}

// GET /contacts — parse CSV from assets/ and return as JSON
export async function contacts(context: FunctionContext): Promise<FunctionResponse> {
  const csv = await context.assets('contacts.csv');
  const [header, ...rows] = csv.trim().split('\n');
  const keys = header.split(',').map((k) => k.trim());
  const parsed = rows.map((row) => {
    const values = row.split(',').map((v) => v.trim());
    return Object.fromEntries(keys.map((k, i) => [k, values[i]]));
  });
  return { statusCode: 200, body: { contacts: parsed } };
}

// POST /sendReminder — send an RCS appointment reminder
export async function sendReminder(
  context: FunctionContext,
  request: FunctionRequest
): Promise<FunctionResponse> {
  const { phone, name, time } = request.body as { phone: string; name: string; time: string };

  if (!phone || !name || !time) {
    return { statusCode: 400, body: { error: 'phone, name, and time are required' } };
  }

  const text = `Hi ${name}! Reminder: you have an appointment on ${time}. Reply to confirm or reschedule.`;
  const appId = context.config.requireVariable('CONVERSATION_APP_ID');

  await context.conversation!.messages.send({
    sendMessageRequestBody: {
      app_id: appId,
      recipient: {
        identified_by: {
          channel_identities: [
            { channel: 'RCS', identity: phone },
            { channel: 'SMS', identity: phone },
          ],
        },
      },
      message: { text_message: { text } },
      channel_priority_order: ['RCS', 'SMS'],
    },
  });

  return { statusCode: 200, body: { status: 'sent' } };
}
