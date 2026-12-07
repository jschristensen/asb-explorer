import { execFileSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import { join } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { getMarkdownTheme } from '@earendil-works/pi-coding-agent';
import { Markdown, Text, matchesKey, truncateToWidth } from '@earendil-works/pi-tui';
import type { Component } from '@earendil-works/pi-tui';
import type { ExtensionAPI, ExtensionContext } from '@earendil-works/pi-coding-agent';

const key = 'project-ticket-widget';
type View = { pinned: number | null; hidden?: boolean };
const initial = (): View => ({ pinned: null });

// A claimed task takes priority over an open task; ties go to the newest ticket.
const query = `WITH active AS (
  SELECT ticket_id FROM tasks WHERE status IN ('claimed','open')
  GROUP BY ticket_id ORDER BY max(status='claimed') DESC, ticket_id DESC LIMIT 1
) SELECT t.id AS ticket, t.outcome, t.plan, a.*
  FROM tickets t LEFT JOIN tasks a ON a.ticket_id=t.id
  WHERE t.id=coalesce(?, (SELECT ticket_id FROM active)) ORDER BY a.id`;

// Outcomes and actions are plain text, never terminal control sequences.
const label = (v: unknown) => String(v).replace(/[\x00-\x1f\x7f-\x9f\s]+/g, ' ').trim();
const bodyText = (v: unknown) => String(v ?? '').replace(/\r\n?/g, '\n').replace(/\t/g, '    ').replace(/[\x00-\x09\x0b-\x1f\x7f-\x9f]/g, '');
function snapshot(path: string, view: View) {
  if (!existsSync(path)) return;
  const db = new DatabaseSync(path, { readOnly: true });
  try {
    const rows = db.prepare(query).all(view.pinned);
    if (!rows.length) return;
    const tasks = rows.filter(r => r.id !== null);
    const done = tasks.filter(r => r.status === 'done').length;
    const title = `Ticket #${rows[0].ticket} · ${label(rows[0].outcome)}`;
    const plan = bodyText(rows[0].plan);
    const lines = [`${title}  [${done}/${tasks.length} done]  /ticket plan`, ...tasks.map(r => {
      const marker = r.status === 'done' ? '✓' : r.status === 'claimed' ? '▶' : '○';
      return `  ${marker} #${r.id} ${label(r.title ?? '') || label(r.action)}${r.status === 'claimed' ? ` (${label(r.worker)})` : ''}`;
    })];
    const details = tasks.map(r => ({
      title: [`Task #${r.id}`, label(r.title ?? '')].filter(Boolean).join(' · '),
      body: bodyText(r.action),
    }));
    return { title, body: plan.trim() ? plan : 'No plan saved for this ticket.', lines, details };
  } finally { db.close(); }
}

type Ticket = NonNullable<ReturnType<typeof snapshot>>;
async function showReader(ctx: ExtensionContext, doc: { title: string; body: string }, format: 'plain' | 'markdown') {
  if (ctx.mode === 'rpc') return ctx.ui.notify(`${doc.title}\n\n${doc.body}`, 'info');
  await ctx.ui.custom<void>((tui, theme, _keys, close) => {
    const content = format === 'markdown' ? new Markdown(doc.body, 0, 0, getMarkdownTheme()) : new Text(doc.body, 0, 0);
    const border = (s: string) => theme.fg('warning', s);
    // Input listeners run before focus dispatch. Escape still dismisses the
    // reader if a subsequent click sends focus back to the editor.
    const unsubscribe = ctx.ui.onTerminalInput(data => {
      if (matchesKey(data, 'escape')) { close(); return { consume: true }; }
    });
    let offset = 0, page = 1, last = 0;
    return {
      render(width) {
        const inner = Math.max(1, width - 6);
        const body = content.render(inner);
        page = Math.max(1, Math.floor(tui.terminal.rows * 0.8) - 6);
        last = Math.max(0, body.length - page);
        offset = Math.min(offset, last);
        const edge = (left: string, right: string) => border(left + '─'.repeat(Math.max(0, width - 2)) + right);
        const row = (s: string) => border('│') + '  ' + truncateToWidth(s, inner, '…', true) + '  ' + border('│');
        const hint = last ? '↑↓ scroll · PgUp/PgDn page · Esc close' : 'Esc close';
        return [edge('╭', '╮'), row(theme.bold(doc.title)), row(''), ...body.slice(offset, offset + page).map(row),
          row(''), row(theme.fg('muted', hint)), edge('╰', '╯')].map(line => truncateToWidth(line, width));
      },
      dispose: unsubscribe,
      invalidate() { content.invalidate(); },
      handleInput(data) {
        if (matchesKey(data, 'escape') || data === 'q') return close();
        const delta = matchesKey(data, 'down') ? 1 : matchesKey(data, 'up') ? -1 :
          matchesKey(data, 'pageDown') ? page : matchesKey(data, 'pageUp') ? -page : 0;
        offset = Math.max(0, Math.min(last, offset + delta));
        if (delta) tui.requestRender();
      },
    };
  }, { overlay: true, overlayOptions: { width: '80%' }, onHandle: handle => handle.focus() });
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
    let ticket: Ticket | undefined;
    try { if (!view.hidden) ticket = snapshot(path, view); lines = ticket?.lines; }
    catch (err) {
      if (String(err).includes('locked')) return; // Retry next refresh.
      lines = ['Ticket widget: cannot read the project-memory database.'];
    }
    const next = JSON.stringify(ticket ?? lines);
    if (previous !== next) {
      if (!lines || ctx.mode === 'rpc') ctx.ui.setWidget(key, lines);
      else {
        const visible = lines.slice(0, 10);
        const rows = lines.length > visible.length ? [...visible, `… ${lines.length - visible.length} more`] : visible;
        ctx.ui.setWidget(key, (): Component => ({
          render: width => rows.map(row => truncateToWidth(row, width)),
          invalidate() {},
          handleMouse(event) {
            if (!ticket || event.button !== 'left' || event.y >= visible.length) return;
            const doc = event.y === 0 ? ticket : ticket.details[event.y - 1];
            if (!doc) return;
            // Fullscreen Pi synthesizes a click only after a handled press.
            if (event.type === 'press') return { handled: true };
            if (event.type === 'click') { void showReader(ctx, doc, event.y === 0 ? 'markdown' : 'plain').catch(() => ctx.ui.notify('Could not open details.', 'warning')); return { handled: true }; }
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
  const toggle = (ctx: ExtensionContext) => save(ctx, { ...view, hidden: !view.hidden });
  pi.registerShortcut('ctrl+alt+t', { description: 'Hide or show the ticket widget', handler: toggle });
  pi.registerCommand('ticket', {
    description: 'Pin a ticket (/ticket <id>), follow active work (/ticket auto), hide/show the widget (/ticket toggle), or read the plan (/ticket plan)',
    async handler(args, ctx) {
      const arg = args.trim();
      if (arg === 'toggle') return toggle(ctx);
      if (arg === 'plan') {
        const ticket = path && snapshot(path, view);
        if (!ticket) return ctx.ui.notify('No active ticket.', 'info');
        return showReader(ctx, ticket, 'markdown');
      }
      if (arg === 'auto') return save(ctx, { ...view, pinned: null });
      if (!/^\d+$/.test(arg) || !Number.isSafeInteger(Number(arg))) {
        return ctx.ui.notify('Use /ticket <id>, /ticket auto, /ticket toggle, or /ticket plan.', 'info');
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
