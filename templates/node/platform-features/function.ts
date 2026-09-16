import type { FunctionContext, FunctionRequest, FunctionResponse } from '@sinch/functions-runtime';
import { DatabaseSync } from 'node:sqlite';

/**
 * Platform Features Showcase — a note-taking API that demonstrates
 * when and how to use each persistence layer:
 *
 *   Cache    → fast reads, TTL-based expiry (hot data)
 *   Storage  → durable file/blob persistence (cold backup)
 *   Database → structured queries and aggregations (stats)
 */

// ─── Helpers ─────────────────────────────────────────────────────────────────

let _db: DatabaseSync | null = null;

function getDb(context: FunctionContext): DatabaseSync {
  if (!_db) {
    _db = new DatabaseSync(context.database);
    _db.exec(`
      CREATE TABLE IF NOT EXISTS stats (
        key TEXT PRIMARY KEY,
        reads INTEGER NOT NULL DEFAULT 0,
        writes INTEGER NOT NULL DEFAULT 0
      )
    `);
  }
  return _db;
}

function incrementStat(db: DatabaseSync, key: string, column: 'reads' | 'writes') {
  const stmt = db.prepare(
    `INSERT INTO stats (key, ${column}) VALUES (?, 1)
     ON CONFLICT(key) DO UPDATE SET ${column} = ${column} + 1`
  );
  stmt.run(key);
}

// ─── POST /notes ─────────────────────────────────────────────────────────────

export async function notes(
  context: FunctionContext,
  request: FunctionRequest
): Promise<FunctionResponse> {
  if (request.method === 'POST') {
    const { key, content } = request.body as { key?: string; content?: string };

    if (!key || !content) {
      return { statusCode: 400, body: { error: 'key and content are required' } };
    }
    if (!/^[a-zA-Z0-9_-]{1,64}$/.test(key)) {
      return { statusCode: 400, body: { error: 'key must be 1-64 alphanumeric characters, hyphens, or underscores' } };
    }

    // Cache: fast reads (1-hour TTL)
    await context.cache.set(`note:${key}`, content, 3600);

    // Storage: durable backup (survives cache eviction)
    await context.storage.write(`notes/${key}.txt`, content);

    // Database: track write count
    const db = getDb(context);
    incrementStat(db, key, 'writes');

    return { statusCode: 201, body: { ok: true, key } };
  }

  // GET /notes?key=name
  if (request.method === 'GET') {
    const key = request.query?.key as string | undefined;

    if (!key || !/^[a-zA-Z0-9_-]{1,64}$/.test(key)) {
      return { statusCode: 400, body: { error: 'query parameter "key" is required (alphanumeric, hyphens, underscores, max 64)' } };
    }

    // Try cache first (fast path)
    let content = await context.cache.get<string>(`note:${key}`);
    let source = 'cache';

    // Fall back to storage (slow path — re-populate cache)
    if (content === null) {
      try {
        const buf = await context.storage.read(`notes/${key}.txt`);
        content = buf.toString();
        source = 'storage';
        // Re-populate cache for next read
        await context.cache.set(`note:${key}`, content, 3600);
      } catch {
        return { statusCode: 404, body: { error: `note "${key}" not found` } };
      }
    }

    // Database: track read count
    const db = getDb(context);
    incrementStat(db, key, 'reads');

    return { statusCode: 200, body: { key, content, source } };
  }

  return { statusCode: 405, body: { error: 'Method not allowed' } };
}

// ─── GET /list ───────────────────────────────────────────────────────────────

export async function list(
  context: FunctionContext
): Promise<FunctionResponse> {
  const files = await context.storage.list('notes/');
  const keys = files
    .filter((f) => f.endsWith('.txt'))
    .map((f) => f.replace('notes/', '').replace('.txt', ''));

  return { statusCode: 200, body: { keys, count: keys.length } };
}

// ─── GET /stats ──────────────────────────────────────────────────────────────

export async function stats(
  context: FunctionContext
): Promise<FunctionResponse> {
  const db = getDb(context);
  const rows = db.prepare('SELECT key, reads, writes FROM stats ORDER BY writes DESC').all();

  return { statusCode: 200, body: { stats: rows } };
}

// ─── GET /health ─────────────────────────────────────────────────────────────

export async function health(
  context: FunctionContext
): Promise<FunctionResponse> {
  const results: Record<string, { status: string; ms: number; error?: string }> = {};

  // Test cache
  const cacheStart = Date.now();
  try {
    await context.cache.set('health-probe', 'ok', 10);
    const val = await context.cache.get<string>('health-probe');
    await context.cache.delete('health-probe');
    results.cache = {
      status: val === 'ok' ? 'pass' : 'fail',
      ms: Date.now() - cacheStart,
    };
  } catch (err: any) {
    results.cache = { status: 'fail', ms: Date.now() - cacheStart, error: err.message };
  }

  // Test storage
  const storageStart = Date.now();
  try {
    await context.storage.write('health-probe.txt', 'ok');
    const buf = await context.storage.read('health-probe.txt');
    await context.storage.delete('health-probe.txt');
    results.storage = {
      status: buf.toString() === 'ok' ? 'pass' : 'fail',
      ms: Date.now() - storageStart,
    };
  } catch (err: any) {
    results.storage = { status: 'fail', ms: Date.now() - storageStart, error: err.message };
  }

  // Test database
  const dbStart = Date.now();
  try {
    const db = getDb(context);
    db.exec('CREATE TABLE IF NOT EXISTS health_probe (id INTEGER PRIMARY KEY)');
    db.exec('INSERT INTO health_probe (id) VALUES (1)');
    const row = db.prepare('SELECT id FROM health_probe WHERE id = 1').get() as any;
    db.exec('DROP TABLE health_probe');
    results.database = {
      status: row?.id === 1 ? 'pass' : 'fail',
      ms: Date.now() - dbStart,
    };
  } catch (err: any) {
    results.database = { status: 'fail', ms: Date.now() - dbStart, error: err.message };
  }

  const overall = Object.values(results).every((r) => r.status === 'pass') ? 'pass' : 'fail';

  return { statusCode: overall === 'pass' ? 200 : 503, body: { status: overall, results } };
}
