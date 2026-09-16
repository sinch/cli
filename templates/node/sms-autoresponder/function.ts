import type { FunctionContext, FunctionRequest, FunctionResponse } from '@sinch/functions-runtime';

const REPLY_CACHE_KEY = 'autoresponder:reply';
const DEFAULT_REPLY = 'Thanks for texting! This number uses an automated response.';

function escapeHtml(s: string): string {
  return s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
           .replace(/"/g, '&quot;').replace(/'/g, '&#x27;');
}

// ─── Dashboard ────────────────────────────────────────────────────────────────

export async function home(
  context: FunctionContext,
  _request: FunctionRequest
): Promise<FunctionResponse> {
  const currentReply = (await context.cache.get<string>(REPLY_CACHE_KEY)) ?? DEFAULT_REPLY;

  const html = `<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8">
  <meta name="viewport" content="width=device-width, initial-scale=1.0">
  <title>SMS Autoresponder</title>
  <style>
    *, *::before, *::after { box-sizing: border-box; margin: 0; padding: 0; }
    body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif; background: #f5f5f7; min-height: 100vh; }
    header { background: #6E1FF2; padding: 16px 24px; display: flex; align-items: center; gap: 12px; }
    header svg { width: 28px; height: 28px; }
    header span { color: #fff; font-size: 18px; font-weight: 700; letter-spacing: -0.3px; }
    .container { max-width: 560px; margin: 48px auto; padding: 0 16px; }
    h1 { font-size: 22px; font-weight: 700; color: #1a1a2e; margin-bottom: 4px; }
    .subtitle { color: #666; font-size: 14px; margin-bottom: 32px; }
    .card { background: #fff; border-radius: 12px; padding: 24px; box-shadow: 0 1px 4px rgba(0,0,0,.08); }
    label { display: block; font-size: 13px; font-weight: 600; color: #444; margin-bottom: 8px; }
    textarea { width: 100%; border: 1.5px solid #e0e0e0; border-radius: 8px; padding: 12px; font-size: 14px; line-height: 1.5; resize: vertical; min-height: 100px; transition: border-color .2s; font-family: inherit; }
    textarea:focus { outline: none; border-color: #6E1FF2; }
    .btn { display: inline-block; margin-top: 16px; padding: 10px 24px; background: #6E1FF2; color: #fff; border: none; border-radius: 8px; font-size: 14px; font-weight: 600; cursor: pointer; transition: background .2s; }
    .btn:hover { background: #5a18cc; }
    .status { margin-top: 12px; font-size: 13px; color: #22c55e; display: none; }
    .status.error { color: #ef4444; }
    .tip { margin-top: 20px; font-size: 12px; color: #888; padding: 10px 14px; background: #f8f4ff; border-radius: 8px; border-left: 3px solid #6E1FF2; }
  </style>
</head>
<body>
  <header>
    <svg viewBox="0 0 32 32" fill="none" xmlns="http://www.w3.org/2000/svg">
      <rect width="32" height="32" rx="6" fill="white" fill-opacity="0.2"/>
      <path d="M8 10h16M8 16h10M8 22h12" stroke="white" stroke-width="2.5" stroke-linecap="round"/>
    </svg>
    <span>Sinch Functions</span>
  </header>
  <div class="container">
    <h1>SMS Autoresponder</h1>
    <p class="subtitle">Set your automatic reply for incoming SMS messages.</p>
    <div class="card">
      <label for="reply">Auto-reply message</label>
      <textarea id="reply" placeholder="Enter your auto-reply...">${escapeHtml(currentReply)}</textarea>
      <button class="btn" onclick="save()">Save reply</button>
      <p class="status" id="status"></p>
      <p class="tip">Incoming SMS messages will receive this reply automatically via Sinch Conversation API.</p>
    </div>
  </div>
  <script>
    async function save() {
      const text = document.getElementById('reply').value.trim();
      const status = document.getElementById('status');
      if (!text) { showStatus('Please enter a reply message.', true); return; }
      try {
        const res = await fetch('/config', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ reply: text }) });
        if (res.ok) showStatus('Reply saved!'); else showStatus('Error saving reply.', true);
      } catch { showStatus('Network error.', true); }
    }
    function showStatus(msg, isError) {
      const el = document.getElementById('status');
      el.textContent = msg;
      el.className = 'status' + (isError ? ' error' : '');
      el.style.display = 'block';
      setTimeout(() => { el.style.display = 'none'; }, 3000);
    }
  </script>
</body>
</html>`;

  return { statusCode: 200, headers: { 'Content-Type': 'text/html' }, body: html };
}

// ─── Config ───────────────────────────────────────────────────────────────────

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

// ─── Webhook ──────────────────────────────────────────────────────────────────

export async function conversationWebhook(
  context: FunctionContext,
  request: FunctionRequest
): Promise<FunctionResponse> {
  // Note: For production use, verify the Sinch webhook signature.
  // See: https://developers.sinch.com/docs/conversation/callbacks/#validating-callbacks
  const body = request.body as Record<string, unknown>;

  // Extract inbound SMS contact and text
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

  await context.conversation.messages.send({
    sendMessageRequestBody: {
      app_id: context.env.CONVERSATION_APP_ID,
      recipient: { contact_id: contactId },
      message: { text_message: { text: replyText } },
    },
  });

  console.info('Auto-reply sent', { contactId });

  return { statusCode: 200, body: { ok: true } };
}
