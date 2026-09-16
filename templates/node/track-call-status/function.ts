import type { FunctionContext, FunctionRequest, FunctionResponse } from '@sinch/functions-runtime';
import { commands, type WebhookRequest } from '@sinch/functions-runtime';
import { DatabaseSync } from 'node:sqlite';

/**
 * Track Call Status — the Functions port of the Voice API v2 "Track Call Status" tutorial.
 *
 * Webhooks are the recommended way to track a call in real time: every `call.*` event the
 * platform delivers to the function root is written to a `call_events` row, so `GET /calls`,
 * `GET /calls?callId=...` and `GET /events` serve the tutorial's polling fallback from our own
 * table instead of calling the Voice API back.
 */

const GREETING_TEXT = process.env.GREETING_TEXT || 'Thank you for calling. This call is being tracked. Goodbye.';

// ─── Database ──────────────────────────────────────────────────────────────

let _db: DatabaseSync | null = null;

function getDb(context: FunctionContext): DatabaseSync {
  if (!_db) {
    _db = new DatabaseSync(context.database);
    _db.exec(`
      CREATE TABLE IF NOT EXISTS call_events (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        call_id TEXT,
        session_id TEXT,
        event TEXT NOT NULL,
        from_number TEXT,
        to_number TEXT,
        direction TEXT,
        call_result TEXT,
        received_at TEXT NOT NULL,
        raw TEXT NOT NULL
      )
    `);
    _db.exec('CREATE INDEX IF NOT EXISTS idx_call_events_call_id ON call_events (call_id)');
    _db.exec('CREATE INDEX IF NOT EXISTS idx_call_events_event ON call_events (event)');
  }
  return _db;
}

/** Record a `call.*` event. Every event that reaches the function root lands here. */
function logEvent(context: FunctionContext, request: WebhookRequest): void {
  const call = (request.call ?? {}) as Record<string, any>;

  const db = getDb(context);
  db.prepare(
    `INSERT INTO call_events (call_id, session_id, event, from_number, to_number, direction, call_result, received_at, raw)
     VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)`
  ).run(
    call.callId ?? null,
    call.sessionId ?? null,
    request.event,
    call.from?.phone?.number ?? null,
    call.to?.phone?.number ?? null,
    call.direction ?? null,
    call.callResult ?? null,
    new Date().toISOString(),
    JSON.stringify(request)
  );
}

// ─── Voice v2 webhook ────────────────────────────────────────────────────────

/**
 * Every handler here needs `context.database`, so this uses the wrapper form: a plain
 * `(context, event)` function — the shape the runtime actually invokes — that closes over
 * `context` and delegates to `context.voice`'s dispatcher.
 */
export const voiceWebhook = async (context: FunctionContext, event: WebhookRequest) =>
  context.voice.onCall({
    incoming: (e) => {
      logEvent(context, e);
      return commands().answer().say(GREETING_TEXT).hangup().build();
    },

    answered: (e) => {
      logEvent(context, e);
    },

    manage: (e) => {
      logEvent(context, e);
    },

    completed: (e) => {
      logEvent(context, e);
    },

    // amd.* and anything else the platform sends that isn't listed above.
    fallback: (e) => {
      logEvent(context, e);
    },
  })(event);

// ─── Polling endpoints ───────────────────────────────────────────────────────

/**
 * GET /calls            — latest 100 calls, grouped by call_id, with their last event and duration
 * GET /calls?callId=... — every event recorded for one call, oldest first
 */
export async function calls(context: FunctionContext, request: FunctionRequest): Promise<FunctionResponse> {
  const db = getDb(context);
  const callId = request.query?.callId as string | undefined;

  if (callId) {
    const rows = db
      .prepare('SELECT * FROM call_events WHERE call_id = ? ORDER BY id ASC')
      .all(callId);

    if (rows.length === 0) {
      return { statusCode: 404, body: { error: `no events recorded for call "${callId}"` } };
    }

    return { statusCode: 200, body: { callId, events: rows } };
  }

  const rows = db
    .prepare(
      `SELECT
         call_id AS callId,
         COUNT(*) AS eventCount,
         MIN(received_at) AS startedAt,
         MAX(received_at) AS lastEventAt,
         (julianday(MAX(received_at)) - julianday(MIN(received_at))) * 86400 AS durationSeconds,
         (SELECT event FROM call_events e2 WHERE e2.call_id = e1.call_id ORDER BY e2.id DESC LIMIT 1) AS lastEvent,
         (SELECT call_result FROM call_events e2 WHERE e2.call_id = e1.call_id AND e2.call_result IS NOT NULL ORDER BY e2.id DESC LIMIT 1) AS callResult,
         (SELECT from_number FROM call_events e2 WHERE e2.call_id = e1.call_id AND e2.from_number IS NOT NULL ORDER BY e2.id DESC LIMIT 1) AS fromNumber,
         (SELECT to_number FROM call_events e2 WHERE e2.call_id = e1.call_id AND e2.to_number IS NOT NULL ORDER BY e2.id DESC LIMIT 1) AS toNumber,
         (SELECT direction FROM call_events e2 WHERE e2.call_id = e1.call_id AND e2.direction IS NOT NULL ORDER BY e2.id DESC LIMIT 1) AS direction
       FROM call_events e1
       GROUP BY call_id
       ORDER BY MAX(received_at) DESC
       LIMIT 100`
    )
    .all();

  return { statusCode: 200, body: { calls: rows } };
}

/** GET /events?event=call.hangup&limit=50 — the raw event log, newest first, optionally filtered. */
export async function events(context: FunctionContext, request: FunctionRequest): Promise<FunctionResponse> {
  const db = getDb(context);
  const eventFilter = request.query?.event as string | undefined;
  const rawLimit = Number(request.query?.limit);
  const limit = Number.isFinite(rawLimit) && rawLimit > 0 ? Math.min(rawLimit, 500) : 50;

  const rows = eventFilter
    ? db
        .prepare('SELECT * FROM call_events WHERE event = ? ORDER BY id DESC LIMIT ?')
        .all(eventFilter, limit)
    : db.prepare('SELECT * FROM call_events ORDER BY id DESC LIMIT ?').all(limit);

  return { statusCode: 200, body: { events: rows } };
}
