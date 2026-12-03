// Claude Code accounts in the AI sessions widget (Settings › Claude Code › Other Claude Code accounts). A session read
// from one of those folders carries the folder's label (`account`); here it becomes a coloured label and edge on the
// session's row, a count per account in the widget's header, an "Account" line in the details, and the widget's own
// Accounts filter. Sessions without an account (~/.claude, Codex, Cursor…) look as they always did.
import { cfg, h, tpv } from '../main.js';

// One colour per account, by its place under Other Claude Code accounts: the first is blue, the second amber… Not
// Claude's own orange, which the ✳ next to the label already uses.
const PALETTE = ['#60a5fa', '#fbbf24', '#a78bfa', '#34d399', '#f472b6', '#22d3ee'];

export function accountColor(label) {
  let i = (cfg.claudeAccounts || []).indexOf(label);
  if (i < 0) { i = 0; for (const c of label) i = (i * 31 + c.charCodeAt(0)) >>> 0; } // not in the list (yet): a colour from its name
  return PALETTE[i % PALETTE.length];
}

/** The widget's Accounts option ("work, personal") as a list; empty shows every session. */
export function wantedAccounts(o = {}) {
  return String(o.accounts || '').split(',').map((a) => a.trim()).filter(Boolean);
}

/** The sessions of the accounts the widget asks for, or all of them when it names none. */
export function filterAccounts(sessions, o) {
  const want = wantedAccounts(o);
  return sessions && want.length ? sessions.filter((s) => want.includes(s.account)) : sessions;
}

/** A small label in the account's colour, or nothing for a session without an account. */
export function accountChip(label) {
  if (!label) return null;
  const chip = h('span', 'acct-chip', label);
  chip.style.setProperty('--acct', accountColor(label));
  return chip;
}

/** The account's colour along the row's edge. */
export function markAccount(row, s) {
  if (!s.account) return;
  row.classList.add('has-acct');
  row.style.setProperty('--acct', accountColor(s.account));
}

/** The widget title's labels when its Accounts option names some. */
export function accountTitle(o) {
  const want = wantedAccounts(o);
  return want.length ? h('span', 'acct-title', want.map(accountChip)) : null;
}

/**
 * With sessions from two accounts or more, the header counts each account: "work 1 working · personal 2 idle". With one
 * account or none, the header's own summary stays.
 */
export function accountSummary(sum, sessions) {
  const groups = new Map();
  for (const s of sessions || []) {
    const key = s.account || '';
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(s);
  }
  if ([...groups.keys()].filter(Boolean).length < 2) return;
  const order = cfg.claudeAccounts || [];
  const rank = (a) => (a === '' ? Infinity : order.includes(a) ? order.indexOf(a) : order.length);
  const parts = [...groups.entries()].sort(([a], [b]) => rank(a) - rank(b) || a.localeCompare(b)).map(([label, list]) => {
    const n = (st) => list.filter((s) => st.includes(s.status)).length;
    const text = [
      n(['busy', 'shell']) ? tpv('{n} working', { n: n(['busy', 'shell']) }) : '',
      n(['waiting']) ? tpv('{n} waiting', { n: n(['waiting']) }) : '',
      n(['idle']) ? tpv('{n} idle', { n: n(['idle']) }) : '',
      n(['completed', 'failed', 'stopped']) ? tpv('{n} finished', { n: n(['completed', 'failed', 'stopped']) }) : '',
    ].filter(Boolean).join(', ') || tpv('{n} sessions', { n: list.length });
    return h('span', 'acct-sum', label ? accountChip(label) : null, ' ' + text);
  });
  sum.replaceChildren(...parts.flatMap((p, i) => (i ? [' · ', p] : [p])));
}
