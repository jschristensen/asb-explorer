import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { execFileSync } from 'node:child_process';
import { DatabaseSync } from 'node:sqlite';
import register from '../extensions/ticket-widget.ts';

test('selects active work, toggles tasks, pins per session, and follows completion', t => {
  const cwd = mkdtempSync(join(tmpdir(), 'pi-ticket-'));
  t.after(() => rmSync(cwd, { recursive: true, force: true }));
  execFileSync('git', ['init', '-q'], { cwd });
  const events = {}, commands = {}, shortcuts = {}, entries = [];
  let lines;
  const ctx = { cwd, hasUI: true, sessionManager: { getBranch: () => entries }, ui: {
    setWidget: (_, value) => { lines = value; }, notify() {},
  } };
  register({ on: (k,v) => events[k]=v, registerCommand: (k,v) => commands[k]=v,
    registerShortcut: (k,v) => shortcuts[k]=v, appendEntry: (customType,data) => entries.push({type:'custom',customType,data}) });
  events.session_start({},ctx);
  t.after(() => events.session_shutdown({},ctx));
  assert.equal(lines, undefined);
  const db = new DatabaseSync(join(cwd,'.git/project-memory.sqlite3'));
  t.after(() => db.close());
  db.exec(readFileSync(new URL('../skills/project-memory/schema.sql', import.meta.url), 'utf8'));
  db.exec(`INSERT INTO tickets(id,outcome) VALUES(1,'First'),(2,'Second');
    INSERT INTO tasks(ticket_id,action,done_when,worker,status) VALUES(1,'Build','works','A','claimed'),(2,'Test','passes',NULL,'open');`);
  events.turn_end({},ctx);
  assert.match(lines[0], /#1.*First/); assert.match(lines[1], /Build/);
  shortcuts['ctrl+alt+t'].handler(ctx); assert.equal(lines.length, 1);
  commands.ticket.handler('2',ctx); assert.match(lines[0], /#2.*Second/);
  events.session_shutdown({},ctx); events.session_start({},ctx);
  assert.equal(lines.length,1); assert.match(lines[0], /#2/);
  commands.ticket.handler('auto',ctx); assert.match(lines[0], /#1/);
  db.exec("UPDATE tasks SET status='done' WHERE ticket_id=1");
  events.turn_end({},ctx); assert.match(lines[0], /#2/);
  db.exec("UPDATE tasks SET status='done'"); events.turn_end({},ctx); assert.equal(lines,undefined);
});
