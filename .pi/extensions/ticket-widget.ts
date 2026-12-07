import { execFileSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import { join } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { truncateToWidth } from '@earendil-works/pi-tui';
import type { Component } from '@earendil-works/pi-tui';
import type { ExtensionAPI, ExtensionContext } from '@earendil-works/pi-coding-agent';

const key = 'project-ticket-widget';
type View = { pinned: number | null; collapsed: boolean; hidden?: boolean };
const initial = (): View => ({ pinned: null, collapsed: false });

// A claimed task takes priority over an open task; ties go to the newest ticket.
const query = `WITH active AS (
  SELECT ticket_id FROM tasks WHERE status IN ('claimed','open')
  GROUP BY ticket_id ORDER BY max(status='claimed') DESC, ticket_id DESC LIMIT 1
) SELECT t.id, t.outcome, a.id AS task, a.action, a.status, a.worker
  FROM tickets t LEFT JOIN tasks a ON a.ticket_id=t.id
  WHERE t.id=coalesce(?, (SELECT ticket_id FROM active)) ORDER BY a.id`;

// Outcomes and actions are plain text, never terminal control sequences.
const label = (v: unknown) => String(v).replace(/[\x00-\x1f\x7f-\x9f\s]+/g, ' ').trim();
function snapshot(path: string, view: View): string[] | undefined {
  if (!existsSync(path)) return;
  const db = new DatabaseSync(path, { readOnly: true });
  try {
    const rows = db.prepare(query).all(view.pinned);
    if (!rows.length) return;
    const tasks = rows.filter(r => r.task !== null);
    const done = tasks.filter(r => r.status === 'done').length;
    const header = `${view.collapsed ? '▸' : '▾'} Ticket #${rows[0].id} · ${label(rows[0].outcome)}  [${done}/${tasks.length} done]  Ctrl+Alt+T`;
    return [header, ...(view.collapsed ? [] : tasks.map(r => {
      const marker = r.status === 'done' ? '✓' : r.status === 'claimed' ? '▶' : '○';
      return `  ${marker} #${r.task} ${label(r.action)}${r.status === 'claimed' ? ` (${label(r.worker)})` : ''}`;
    }))];
  } finally { db.close(); }
}

export default function register(pi: ExtensionAPI) {
  let path: string | undefined, previous: string | undefined;
  let timer: ReturnType<typeof setInterval> | undefined;
  let view = initial();
  function restore(ctx: ExtensionContext) {
    view = initial();
    for (const entry of ctx.sessionManager.getBranch()) {
      if (entry.type === 'custom' && entry.customType === key) view = entry.data as View;
    }
  }
  function render(ctx: ExtensionContext) {
    if (!ctx.hasUI || !path) return;
    let lines: string[] | undefined;
    try { if (!view.hidden) lines = snapshot(path, view); }
    catch (err) {
      if (String(err).includes('locked')) return; // Retry next refresh.
      lines = ['Ticket widget: cannot read the project-memory database.'];
    }
    const next = JSON.stringify(lines);
    if (previous !== next) {
      if (!lines || ctx.mode === 'rpc') ctx.ui.setWidget(key, lines);
      else {
        const rows = lines.length > 10 ? [...lines.slice(0, 10), `… ${lines.length - 10} more`] : lines;
        ctx.ui.setWidget(key, (): Component => ({
          render: width => rows.map(row => truncateToWidth(row, width)),
          invalidate() {},
          handleMouse(event) {
            if (event.y !== 0 || event.button !== 'left') return;
            // Fullscreen Pi synthesizes a click only after a handled press.
            if (event.type === 'press') return { handled: true };
            if (event.type === 'click') { toggleTasks(ctx); return { handled: true }; }
          },
        }));
      }
    }
    previous = next;
  }
  function save(ctx: ExtensionContext, next: View) {
    view = next;
    pi.appendEntry(key, view);
    render(ctx);
  }
  const toggleTasks = (ctx: ExtensionContext) => save(ctx, { ...view, collapsed: !view.collapsed });
  const toggle = (ctx: ExtensionContext) => save(ctx, { ...view, hidden: !view.hidden });
  pi.registerShortcut('ctrl+alt+t', { description: 'Hide or show the ticket widget', handler: toggle });
  pi.registerCommand('ticket', {
    description: 'Pin a ticket (/ticket <id>), follow active work (/ticket auto), hide/show the widget (/ticket toggle), or fold tasks (/ticket tasks)',
    async handler(args, ctx) {
      const arg = args.trim();
      if (arg === 'toggle') return toggle(ctx);
      if (arg === 'tasks') return toggleTasks(ctx);
      if (arg === 'auto') return save(ctx, { ...view, pinned: null });
      if (!/^\d+$/.test(arg) || !Number.isSafeInteger(Number(arg))) {
        return ctx.ui.notify('Use /ticket <id>, /ticket auto, /ticket toggle, or /ticket tasks.', 'info');
      }
      const next = { ...view, pinned: Number(arg) };
      try {
        if (!path || !snapshot(path, next)) return ctx.ui.notify(`No ticket #${arg} in project memory.`, 'warning');
      } catch { return ctx.ui.notify('Cannot read the project-memory database.', 'warning'); }
      save(ctx, next);
    },
  });
  pi.on('session_start', (_, ctx) => {
    if (!ctx.hasUI) return;
    try {
      path = join(execFileSync('git', ['rev-parse', '--path-format=absolute', '--git-common-dir'], { cwd: ctx.cwd, encoding: 'utf8' }).trim(), 'project-memory.sqlite3');
    } catch { return; }
    restore(ctx);
    render(ctx);
    // Other workers write through separate processes even while this session is idle.
    timer = setInterval(() => render(ctx), 3000);
    timer.unref();
  });
  pi.on('turn_end', (_, ctx) => render(ctx));
  pi.on('session_tree', (_, ctx) => { restore(ctx); render(ctx); });
  pi.on('session_shutdown', (_, ctx) => {
    clearInterval(timer);
    if (ctx.hasUI) ctx.ui.setWidget(key, undefined);
    previous = path = undefined;
  });
}
