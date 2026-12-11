// AI quotas as bars. A card too short for its rings (a half-height widget whose cards stack, say) clips them, so it shows
// each limit as a bar instead: the label, the bar with the pace tick, the percent, and under them the reset time and the
// pace. The widget's Style option picks Auto (bars only where rings don't fit), Rings or Bars.
import { fmtReset, h, paceInfo, quotaText } from '../main.js';

// Below this card height (CSS px) the rings don't fit: the head, a readable dial, its three lines and the footer.
const RING_MIN_HEIGHT = 185;
// Below this one even the bars' second lines (reset and pace) are left out.
const TIGHT_HEIGHT = 110;

/** The bars for one card's limits; the card's style decides whether they or the rings show. */
export function quotaBars(limits) {
  if (!limits?.length) return null;
  const bars = h('div', 'q-bars');
  for (const l of limits) {
    const pace = paceInfo(l);
    const fill = h('span', 'q-bar-fill');
    fill.style.width = Math.max(0, Math.min(100, l.percent)) + '%';
    const track = h('span', 'q-bar-track', fill);
    // the same colours as the ring: amber from 80 %, red from 95 % or when Anthropic says so
    if (l.percent >= 95 || l.severity === 'critical') track.style.setProperty('--qc', 'var(--err)');
    else if (l.percent >= 80 || l.severity === 'warning') track.style.setProperty('--qc', 'var(--warn)');
    if (pace?.elapsed != null) {
      const tick = h('span', 'q-bar-tick');
      tick.style.left = (pace.elapsed * 100).toFixed(1) + '%'; // how far through its window the limit is, as on the ring
      track.append(tick);
    }
    // a monthly spend has no reset time: the amount ("$103.09 / $600.00") goes there instead, as on the ring
    const reset = fmtReset(l.resetsAt) || quotaText(l.resetDescription) || null;
    bars.append(h('span', 'q-bar-label', quotaText(l.label)), track, h('span', 'q-bar-pct', String(Math.round(l.percent)), h('small', null, '%')));
    // the second line only when there is something to say (a monthly spend has neither a reset nor a pace);
    // append() would write a null as the text "null"
    if (reset || pace) bars.append(h('span', 'q-bar-sub', reset, reset && pace ? ' · ' : null, pace ? h('span', 'q-pace ' + pace.cls, pace.text) : null));
  }
  return bars;
}

/**
 * Whether the card's rings run past its footer or its bottom edge. The rings take their size from the whole widget's
 * height, not the card's, so two cards stacked in a tall widget clip them as surely as a short widget does.
 */
function ringsOverflow(card) {
  const rings = card.querySelector(':scope > .q-rings');
  if (!rings) return false;
  const foot = card.querySelector(':scope > .q-foot');
  const box = card.getBoundingClientRect();
  const limit = foot && foot.textContent.trim() ? foot.getBoundingClientRect().top : box.bottom - 4;
  let bottom = 0;
  for (const ring of rings.children) bottom = Math.max(bottom, ring.getBoundingClientRect().bottom);
  return bottom > limit + 1;
}

/** Shows bars or rings on each card of the grid, by the widget's Style option and whether the rings fit the card. */
export function fitQuotaCards(grid, style) {
  for (const card of grid.querySelectorAll('.q-card')) {
    if (!card.querySelector(':scope > .q-bars')) continue;
    const height = card.clientHeight;
    let bars = style === 'bars';
    if (style !== 'bars' && style !== 'rings' && height > 0) {
      // Auto: measured with the rings showing, since the bars would hide them
      card.classList.remove('q-as-bars', 'q-bars-tight');
      bars = height < RING_MIN_HEIGHT || ringsOverflow(card);
    }
    card.classList.toggle('q-as-bars', bars);
    card.classList.toggle('q-bars-tight', bars && height > 0 && height < TIGHT_HEIGHT);
  }
}

/** Fits the cards again whenever the widget changes size (rotation, the editor's live preview, a new layout). */
export function watchQuotaCards(grid, style) {
  if (typeof ResizeObserver !== 'function') return;
  const watch = new ResizeObserver(() => {
    if (!grid.isConnected) { watch.disconnect(); return; } // the widget was taken off the page
    fitQuotaCards(grid, style());
  });
  watch.observe(grid);
}
