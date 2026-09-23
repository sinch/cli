# Platform Features Demo

A note-taking API that uses all three persistence layers Sinch Functions gives you: cache, storage, and a SQLite database.

## When to use each layer

| Layer | Best for | Example |
|-------|----------|---------|
| **Cache** | Hot data, session state, rate limiting | Recent notes, user sessions |
| **Storage** | Files, blobs, durable backups | Note archives, uploaded files |
| **Database** | Structured queries, aggregations | Access statistics, analytics |

## Endpoints

| Method | Path | Description |
|--------|------|--------------|
| POST | `/notes` | Create a note (cache + storage + SQLite stats) |
| GET | `/notes?key=name` | Read a note (cache-first, storage fallback) |
| GET | `/list` | List all note keys from storage |
| GET | `/stats` | Read/write counts from SQLite |
| GET | `/health` | Verify all three persistence layers |

## How it works

When you **create** a note:
1. Written to **cache** for fast subsequent reads (1-hour TTL)
2. Backed up to **storage** for durability (survives cache eviction)
3. Write counter incremented in **SQLite**

When you **read** a note:
1. Check **cache** first (fast path)
2. Fall back to **storage** if cache miss (re-populates cache)
3. Read counter incremented in **SQLite**

## Local development

```bash
sinch functions dev
# Open test.http in VS Code with REST Client extension
```
