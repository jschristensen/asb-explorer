#!/usr/bin/env bash
# Run from the project directory whose Pi history you want to recall.
set -euo pipefail
umask 077
skill=$(cd "$(dirname "$0")" && pwd)
common=$(git rev-parse --path-format=absolute --git-common-dir)
db=$common/project-memory.sqlite3
sqlite3 -bail -cmd '.timeout 10000' "$db" < "$skill/schema.sql"
# Existing clones predate tickets.plan. Two worktrees can race on first sync.
has_plan() {
  sqlite3 -bail -cmd '.timeout 10000' "$db" "SELECT count(*) FROM pragma_table_info('tickets') WHERE name='plan';"
}
if [[ $(has_plan) == 0 ]]; then
  sqlite3 -bail -cmd '.timeout 10000' "$db" 'ALTER TABLE tickets ADD COLUMN plan TEXT;' || [[ $(has_plan) == 1 ]]
fi
root=$(git rev-parse --show-toplevel)
history=${PI_CODING_AGENT_DIR:-$HOME/.pi/agent}/sessions
shopt -s nullglob
sync_dir() {
  local cwd=$1 key file
  key=$(printf '%s' "${cwd#/}" | tr '/:\\' '-')
  local files=("$history/--$key--/"*.jsonl)
  if [[ -f ${PI_SESSION_FILE:-} ]]; then files+=("$PI_SESSION_FILE"); fi
  for file in "${files[@]}"; do
    jq -sr --arg cwd "$cwd" -f "$skill/session.jq" "$file" || return 1
  done
}
{
  printf 'BEGIN IMMEDIATE;\n'
  sync_dir "$root"
  if [[ $(pwd -P) != "$root" ]]; then sync_dir "$(pwd -P)"; fi
  printf 'COMMIT;\n'
} | sqlite3 -bail -cmd '.timeout 10000' "$db"
printf '%s\n' "$db"
