import type { FunctionContext, FunctionRequest, FunctionResponse } from '@sinch/functions-runtime';
import { onCall, endpointNumber, type CallEvent } from '@sinch/functions-runtime/voice';
import { DatabaseSync } from 'node:sqlite';

/**
 * Track Call Status: every `call.*` event the platform delivers to the function root is written
 * to a `call_events` row, then served back through a small polling API and a live dashboard.
 */

export const voiceWebhook = onCall({
  incoming: (call, builder, context) => {
    logEvent(context, call);
    return builder.answer().say('Thank you for calling. This call is being tracked. Goodbye.').hangup();
  },

  completed: (call, builder, context) => {
    logEvent(context, call);
  },
});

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
function logEvent(context: FunctionContext, request: CallEvent): void {
  const db = getDb(context);
  db.prepare(
    `INSERT INTO call_events (call_id, session_id, event, from_number, to_number, direction, call_result, received_at, raw)
     VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)`
  ).run(
    request.callId,
    request.sessionId,
    request.event,
    endpointNumber(request.from) || null,
    endpointNumber(request.to) || null,
    request.direction ?? null,
    request.callResult ?? null,
    new Date().toISOString(),
    JSON.stringify(request)
  );
}
