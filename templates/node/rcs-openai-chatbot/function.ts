import type { FunctionContext, FunctionRequest, FunctionResponse } from '@sinch/functions-runtime';

/**
 * RCS Appointment Reminder — AI chatbot + appointment dashboard.
 *
 * public/index.html   → auto-served at GET / (no home export needed)
 * GET  /contacts      → reads assets/contacts.csv, returns JSON
 * POST /sendReminder  → sends RCS reminder via Conversation API
 * POST /webhook/conversation → inbound Conversation API → OpenAI → reply
 */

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

  await context.conversation!.messages.send({
    sendMessageRequestBody: {
      app_id: context.env!.CONVERSATION_APP_ID!,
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

// POST /webhook/conversation — inbound Conversation API message → OpenAI → reply
export async function conversationWebhook(
  context: FunctionContext,
  request: FunctionRequest
): Promise<FunctionResponse> {
  const event = request.body as any;

  if (event.message?.direction !== 'TO_APP') {
    return { statusCode: 200, body: {} };
  }

  const userText = event.message?.contact_message?.text_message?.text;
  const contactId = event.message?.contact_id;
  const channelIdentity = event.message?.channel_identity;

  if (!userText || !contactId) {
    return { statusCode: 200, body: {} };
  }

  console.log(`Message from ${contactId}: ${userText}`);

  try {
    const cacheKey = `openai:response:${contactId}`;
    const previousResponseId = await context.cache.get<string>(cacheKey);

    const systemPrompt =
      context.env?.SYSTEM_PROMPT || 'You are a helpful assistant. Be concise and friendly.';
    const model = context.env?.OPENAI_MODEL || 'gpt-4o-mini';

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
        Authorization: `Bearer ${context.env?.OPENAI_API_KEY}`,
      },
      body: JSON.stringify(openaiBody),
    });

    const data = (await res.json()) as any;
    const aiResponse =
      data.output?.[0]?.content?.[0]?.text || 'Sorry, I could not generate a response.';

    if (data.id) {
      await context.cache.set(cacheKey, data.id, 86400);
    }

    const phone = channelIdentity?.identity;
    await context.conversation!.messages.send({
      sendMessageRequestBody: {
        app_id: context.env!.CONVERSATION_APP_ID!,
        recipient: {
          identified_by: {
            channel_identities: [
              { channel: 'RCS', identity: phone },
              { channel: 'SMS', identity: phone },
            ],
          },
        },
        message: { text_message: { text: aiResponse } },
        channel_priority_order: ['RCS', 'SMS'],
      },
    });

    return { statusCode: 200, body: { status: 'ok' } };
  } catch (err: any) {
    console.error(`Error processing message from ${contactId}:`, err);
    return { statusCode: 200, body: { status: 'error', message: err.message } };
  }
}
