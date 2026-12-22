// How full a Claude Code chat's context window is, in the AI sessions widget: a small ring and the percent in the
// session's meta line (amber from 70 %, red from 90 %), and a "Context used" line in its details. The agent sends
// contextPercent only for a chat whose Claude Code status line is PhoneBox's (tools/install-claude-context.py), after
// its first reply. The widget's "Context used" option (on unless turned off) hides the ring.
import { h, tp } from '../main.js';

const WARN = 70;
const FULL = 90;

const tokens = (n) => (n >= 1e6 ? +(n / 1e6).toFixed(1) + 'M' : n >= 1e3 ? Math.round(n / 1e3) + 'k' : String(n));

/** ok, warn (from 70 %) or full (from 90 %). */
export function contextLevel(pct) {
  return pct >= FULL ? 'full' : pct >= WARN ? 'warn' : 'ok';
}

/** "42% · 84k / 200k" (the tokens in the window and its size), or just the percent without the counts; null without a percent. */
export function contextText(s) {
  if (s.contextPercent == null) return null;
  return Math.round(s.contextPercent) + '%' + (s.lastInputTokens != null && s.contextWindow ? ` · ${tokens(s.lastInputTokens)} / ${tokens(s.contextWindow)}` : '');
}

/** The ring and percent for a session's meta line, or nothing (no figures yet, or the option is off). */
export function contextChip(s, o = {}) {
  if (o.context === false || s.contextPercent == null) return null;
  const chip = h('span', 'ctx-chip ctx-' + contextLevel(s.contextPercent), h('i', 'ctx-ring'), Math.round(s.contextPercent) + '%');
  chip.style.setProperty('--ctx-pct', String(s.contextPercent));
  chip.title = tp('Context used') + ': ' + contextText(s);
  return chip;
}
