CREATE TABLE IF NOT EXISTS memories (
  id INTEGER PRIMARY KEY, fact TEXT NOT NULL UNIQUE, source TEXT NOT NULL,
  saved_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
-- FTS5 stores the transcript itself; no second copy or index triggers.
CREATE VIRTUAL TABLE IF NOT EXISTS session USING fts5(id UNINDEXED, cwd UNINDEXED, transcript);
CREATE TABLE IF NOT EXISTS tickets (id INTEGER PRIMARY KEY, outcome TEXT NOT NULL, plan TEXT);
CREATE TABLE IF NOT EXISTS tasks (
  id INTEGER PRIMARY KEY, ticket_id INTEGER NOT NULL REFERENCES tickets(id),
  title TEXT, action TEXT NOT NULL, done_when TEXT NOT NULL, worker TEXT,
  status TEXT NOT NULL DEFAULT 'open' CHECK(status IN ('open','claimed','done')),
  CHECK(status <> 'claimed' OR worker IS NOT NULL)
);
