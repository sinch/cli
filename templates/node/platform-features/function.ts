import type { FunctionContext, FunctionRequest, FunctionResponse } from '@sinch/functions-runtime';
import { DatabaseSync } from 'node:sqlite';

/** Platform Features Showcase — a note-taking API exercising cache, storage, and database together. */

const KEY_PATTERN = /^[a-zA-Z0-9_-]{1,64}$/;

export async function notes(
  context: FunctionContext,
  request: FunctionRequest
): Promise<FunctionResponse> {
  if (request.method === 'POST') {
    const { key, content } = request.body as { key?: string; content?: string };

    if (!key || !content) {
      return { statusCode: 400, body: { error: 'key and content are required' } };
    }
    if (!KEY_PATTERN.test(key)) {
      return { statusCode: 400, body: { error: 'key must be 1-64 alphanumeric characters, hyphens, or underscores' } };
    }

    await context.cache.set(`note:${key}`, content, 3600);
    await context.storage.write(`notes/${key}.txt`, content);

    const db = getDb(context);
    incrementStat(db, key, 'writes');

    return { statusCode: 201, body: { ok: true, key } };
  }

  // GET /notes?key=name
  if (request.method === 'GET') {
    const key = request.query?.key as string | undefined;

    if (!key || !KEY_PATTERN.test(key)) {
      return { statusCode: 400, body: { error: 'query parameter "key" is required (alphanumeric, hyphens, underscores, max 64)' } };
    }

    let content = await context.cache.get<string>(`note:${key}`);
    let source = 'cache';

    if (content === null) {
      try {
        const buf = await context.storage.read(`notes/${key}.txt`);
        content = buf.toString();
        source = 'storage';
        await context.cache.set(`note:${key}`, content, 3600);
      } catch {
        return { statusCode: 404, body: { error: `note "${key}" not found` } };
      }
    }

    const db = getDb(context);
    incrementStat(db, key, 'reads');

    return { statusCode: 200, body: { key, content, source } };
  }

  return { statusCode: 405, body: { error: 'Method not allowed' } };
}

export async function list(
  context: FunctionContext
): Promise<FunctionResponse> {
  const files = await context.storage.list('notes/');
  const keys = files
    .filter((f) => f.endsWith('.txt'))
    .map((f) => f.replace('notes/', '').replace('.txt', ''));

  return { statusCode: 200, body: { keys, count: keys.length } };
}

export async function stats(
  context: FunctionContext
): Promise<FunctionResponse> {
  const db = getDb(context);
  const rows = db.prepare('SELECT key, reads, writes FROM stats ORDER BY writes DESC').all();

  return { statusCode: 200, body: { stats: rows } };
}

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
  db.prepare(
    `INSERT INTO stats (key, ${column}) VALUES (?, 1)
     ON CONFLICT(key) DO UPDATE SET ${column} = ${column} + 1`
  ).run(key);
}
