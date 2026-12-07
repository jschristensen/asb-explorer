#!/usr/bin/env bash
# Exercise the Pi skill against an isolated clone, never real session history.
set -euo pipefail
sync=$(cd "$(dirname "$0")/.." && pwd)/sync.sh
tmp=$(mktemp -d); trap 'rm -rf "$tmp"' EXIT
cd "$tmp"; git init -q
export PI_CODING_AGENT_DIR=$tmp/no-history
unset PI_SESSION_FILE
db=.git/project-memory.sqlite3
sqlite3 "$db" "CREATE TABLE tickets(id INTEGER PRIMARY KEY, outcome TEXT NOT NULL); INSERT INTO tickets VALUES(7,'legacy');"
sqlite3 "$db" "CREATE TABLE tasks(id INTEGER PRIMARY KEY, ticket_id INTEGER, action TEXT, done_when TEXT, worker TEXT, status TEXT); INSERT INTO tasks VALUES(1,7,'legacy action','works',NULL,'open');"
bash "$sync" >/dev/null
sqlite3 "$db" "UPDATE tasks SET title='Legacy task' WHERE id=1;"
sqlite3 "$db" "UPDATE tickets SET plan='approved' WHERE id=7;"
bash "$sync" >/dev/null
[[ $(sqlite3 "$db" 'SELECT id,outcome,plan FROM tickets') == '7|legacy|approved' ]]
[[ $(sqlite3 "$db" 'SELECT action,title FROM tasks') == 'legacy action|Legacy task' ]]
rm "$db"
bash "$sync" >/dev/null
sqlite3 "$db" "INSERT INTO tickets(outcome,plan) VALUES('new','verified plan');"
