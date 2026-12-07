import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { execFileSync } from 'node:child_process';
import { DatabaseSync } from 'node:sqlite';
import { createRequire, registerHooks } from 'node:module';
import { pathToFileURL } from 'node:url';
// Resolve the same TUI package that the Pi extension loader provides.
const piRequire = createRequire(join(execFileSync('npm', ['root','-g'], { encoding:'utf8' }).trim(), '@earendil-works/pi-coding-agent/package.json'));
const tuiURL = pathToFileURL(piRequire.resolve('@earendil-works/pi-tui')).href;
const sdkURL = pathToFileURL(piRequire.resolve('./dist/index.js')).href;
registerHooks({ resolve(specifier, context, next) {
  if (specifier === '@earendil-works/pi-coding-agent') return { url:sdkURL, shortCircuit:true };
  return specifier === '@earendil-works/pi-tui'
    ? { url: tuiURL, shortCircuit: true } : next(specifier, context);
} });
const { initTheme } = await import('@earendil-works/pi-coding-agent');
initTheme('dark');
const { stripTerminalSequences } = await import('@earendil-works/pi-tui');
const { default: register } = await import('../extensions/ticket-widget.ts');

test('selects active work, opens the plan without folding tasks, pins per session, and follows completion', t => {
  const cwd = mkdtempSync(join(tmpdir(), 'pi-ticket-'));
  t.after(() => rmSync(cwd, { recursive: true, force: true }));
  execFileSync('git', ['init', '-q'], { cwd });
  const events = {}, commands = {}, shortcuts = {}, entries = [];
  let lines, widget, planView, terminalInput, focused = false, closed = false;
  const ctx = { cwd, hasUI: true, sessionManager: { getBranch: () => entries }, ui: {
    onTerminalInput(fn) { terminalInput = fn; return () => { terminalInput = undefined; }; },
    custom(factory, options) {
      planView = factory({terminal:{rows:24}, requestRender(){}}, { fg:(_,s)=>s, bold:s=>s }, {}, () => { closed = true; planView.dispose?.(); });
      options.onHandle?.({ focus() { focused = true; } });
    },
    setWidget: (_, value) => { widget = typeof value === 'function' ? value() : undefined; lines = widget?.render(100) ?? value; }, notify() {},
  } };
  register({ on: (k,v) => events[k]=v, registerCommand: (k,v) => commands[k]=v,
    registerShortcut: (k,v) => shortcuts[k]=v, appendEntry: (customType,data) => entries.push({type:'custom',customType,data}) });
  events.session_start({},ctx);
  t.after(() => events.session_shutdown({},ctx));
  assert.equal(lines, undefined);
  const db = new DatabaseSync(join(cwd,'.git/project-memory.sqlite3'));
  t.after(() => db.close());
  db.exec(readFileSync(new URL('../skills/project-memory/schema.sql', import.meta.url), 'utf8'));
  db.exec(`INSERT INTO tickets(id,outcome,plan) VALUES(1,'First','**Check dependencies**\n\nRun tests'),(2,'Second',NULL);
    INSERT INTO tasks(ticket_id,action,done_when,worker,status) VALUES(1,'Build','works','A','claimed'),(2,'Test','passes',NULL,'open');`);
  events.turn_end({},ctx);
  assert.match(lines[0], /#1.*First/); assert.match(lines[1], /Build/);
  db.exec("UPDATE tasks SET title='Compile app' WHERE ticket_id=1");
  events.turn_end({},ctx); assert.equal(lines[1], '  ▶ #1 Compile app (A)');
  shortcuts['ctrl+alt+t'].handler(ctx); assert.equal(lines, undefined);
  events.turn_end({},ctx); assert.equal(lines, undefined);
  commands.ticket.handler('toggle',ctx); assert.equal(lines.length, 2);
  assert.equal(widget.handleMouse({ type:'press', button:'left', y:1 })?.handled, true);
  widget.handleMouse({ type:'click', button:'left', y:1 });
  const taskModal = stripTerminalSequences(planView.render(60).join('\n'));
  assert.match(taskModal, /Task #1 · Compile app/); assert.match(taskModal, /Build/);
  terminalInput('\x1b'); closed = false; focused = false;
  assert.equal(widget.handleMouse({ type:'press', button:'left', y:0 }).handled, true);
  widget.handleMouse({ type:'click', button:'left', y:0 }); assert.equal(lines.length, 2);
  const modal = stripTerminalSequences(planView.render(60).join('\n'));
  assert.match(modal, /╭─/); assert.match(modal, /│  Check dependencies/); assert.doesNotMatch(modal, /\*\*/);
  assert.ok(focused); assert.deepEqual(terminalInput('\x1b'), { consume:true });
  assert.ok(closed); assert.equal(terminalInput, undefined);
  commands.ticket.handler('2',ctx); assert.match(lines[0], /#2.*Second/);
  events.session_shutdown({},ctx); events.session_start({},ctx);
  assert.equal(lines.length,2); assert.match(lines[0], /#2/);
  commands.ticket.handler('plan',ctx); assert.match(planView.render(60).join('\n'), /No plan saved/);
  commands.ticket.handler('auto',ctx); assert.match(lines[0], /#1/);
  db.exec("UPDATE tasks SET status='done' WHERE ticket_id=1");
  events.turn_end({},ctx); assert.match(lines[0], /#2/);
  db.exec("UPDATE tasks SET status='done'"); events.turn_end({},ctx); assert.equal(lines,undefined);
});
