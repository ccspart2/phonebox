// One calendar view for the calendars set up in Settings › General › Calendars (Google, Outlook, iCloud… ICS feeds,
// GET /api/calendar): the events of up to four of them together in one time grid, a day to a week wide, coloured by
// calendar, with each calendar's name (as named in Settings) in the legend.
// Events at the same time are drawn over each other, each later one set in a little and on top, so both stay readable;
// nothing warns about them, as a work and a home calendar overlap all the time. ‹ › move by the days shown (the agent
// sends two weeks); a tap on an event shows it whole. On a short screen (a phone) the hours scroll.
import { D, LOCALE, en, fmtClock, fmtDur, h, haptic, hour12, t, tp, tpv } from '../main.js';
import { W } from '../registry.js';

export const MAX_CALENDARS = 4;
const AHEAD = 14; // days the agent sends (CalendarMonitor.DaysAhead)
const FROM = 8, TO = 20; // the hours always shown; events outside them widen the grid
const MIN_HOUR_PX = 34; // shorter than this, the hours scroll instead of shrinking
const BACK_TO_TODAY_MS = 3 * 60_000; // ‹ › go back to today this long after the last tap
const SHORT_MS = 50 * 60_000; // an event shorter than this gets one line (45 min is too short for two on a tablet)
const PLACE_MS = 80 * 60_000; // the location only on an event at least this long: shorter ones have room for two lines
const ALL_DAY_LANES = 2;

const dayStart = (ms) => { const d = new Date(ms); return new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime(); };
// from the date, not by adding 24 h, so a day stays a calendar day when the clocks change
const addDays = (ms, n) => { const d = new Date(ms); return new Date(d.getFullYear(), d.getMonth(), d.getDate() + n).getTime(); };
const hm = (ms) => { const d = new Date(ms); return fmtClock(d.getHours(), d.getMinutes()); };
const hourLabel = (H) => (hour12() ? `${H % 12 || 12} ${H % 24 < 12 ? 'AM' : 'PM'}` : `${String(H % 24).padStart(2, '0')}:00`);
const hourOf = (ms, day) => (ms - day) / 36e5;
const lc = (s) => String(s ?? '').trim().toLowerCase();

/** How many days fit side by side: a column keeps room for a title. */
export function autoDays(width) {
  return width / 7 >= 120 ? 7 : width / 5 >= 120 ? 5 : width / 3 >= 110 ? 3 : 1;
}

/**
 * The calendars this view shows, in order, at most MAX_CALENDARS: the ones named in the widget's option (in that
 * order), else the first ones set up. `list` comes from the agent (Settings order); an agent from before that list
 * gives none, and the events' own calendars stand in.
 * @returns {{ name: string, color: string }[]}
 */
export function chosenCalendars(list, events, only) {
  let all = Array.isArray(list) && list.length ? list : [];
  if (!all.length) {
    const seen = new Map();
    for (const e of events || []) if (!seen.has(e.calendar)) seen.set(e.calendar, { name: e.calendar, color: e.color });
    all = [...seen.values()];
  }
  const picked = only.length ? only.map((n) => all.find((c) => lc(c.name) === n)).filter(Boolean) : all;
  return picked.filter((c, i) => picked.findIndex((x) => lc(x.name) === lc(c.name)) === i).slice(0, MAX_CALENDARS);
}

/**
 * Lays out one day's timed events: each gets a level, how far it is set in.
 * Sorted by start, longer first, so the earlier and longer event lies underneath; a later one takes the lowest level
 * that no event still running at its start holds.
 * @param {{ s: number, e: number }[]} segs the events' parts on this day (start and end in ms, end > start)
 * @returns {{ s: number, e: number, level: number }[]} the same objects, sorted, with their level
 */
export function layoutDay(segs) {
  const out = [...segs].sort((a, b) => a.s - b.s || (b.e - b.s) - (a.e - a.s));
  for (const [i, seg] of out.entries()) {
    const held = new Set();
    for (const prev of out.slice(0, i)) if (prev.e > seg.s) held.add(prev.level);
    let level = 0;
    while (held.has(level)) level++;
    seg.level = level;
  }
  return out;
}

/**
 * All-day events across the days shown: the first and last column each covers, packed into lanes.
 * @returns {{ lanes: { ev: object, from: number, to: number }[][], hidden: number[] }} hidden: per day, how many did not fit
 */
export function layoutAllDay(events, cols, lanesMax = ALL_DAY_LANES) {
  const last = addDays(cols[cols.length - 1], 1);
  const items = events.filter((e) => e.allDay && e.end > cols[0] && e.start < last).map((ev) => {
    const from = Math.max(0, cols.findIndex((d, i) => (cols[i + 1] ?? last) > ev.start));
    let to = cols.length - 1;
    while (to > from && cols[to] >= ev.end) to--;
    return { ev, from, to };
  }).sort((a, b) => a.from - b.from || (b.to - b.from) - (a.to - a.from));
  const lanes = [], hidden = cols.map(() => 0);
  for (const it of items) {
    const lane = lanes.find((l) => l.every((o) => o.to < it.from || o.from > it.to));
    if (lane) lane.push(it);
    else if (lanes.length < lanesMax) lanes.push([it]);
    else for (let c = it.from; c <= it.to; c++) hidden[c]++;
  }
  return { lanes, hidden };
}

W.schedule = {
  needs: ['calendar', 'tick'],
  create(box, { o } = {}) {
    box.classList.add('sc-w');
    const only = String(o.calendars || '').split(',').map(lc).filter(Boolean);
    let offset = 0, navAt = 0, lastKey = '', pop = null, scroller = null, scrolledFor = '';

    const go = (dir, days) => {
      haptic?.();
      offset = dir === 0 ? 0 : Math.max(0, Math.min(AHEAD - days, offset + dir * days));
      navAt = Date.now();
      lastKey = '';
      render();
    };

    const closePop = () => { pop?.remove(); pop = null; };
    const showEvent = (ev) => {
      closePop();
      haptic?.();
      const now = Date.now();
      const day = new Date(ev.start).toLocaleDateString(LOCALE, { weekday: 'long', day: 'numeric', month: 'long' });
      const when = ev.allDay ? tp('All day') : `${hm(ev.start)} – ${hm(ev.end)} · ${fmtDur(ev.end - ev.start)}`;
      const left = !ev.allDay && ev.start <= now && ev.end > now ? tpv('Happening now · {dur} left', { dur: fmtDur(ev.end - now) }) : null;
      const card = h('div', 'sc-pop-card',
        h('span', 'sc-pop-cal', h('i', 'sc-dot'), ev.calendar || tp('Calendar')),
        h('div', 'sc-pop-t', ev.title || tp('(No title)')),
        h('div', 'sc-pop-m', day),
        h('div', 'sc-pop-m', when),
        ev.location ? h('div', 'sc-pop-m', ev.location) : null,
        left ? h('div', 'sc-pop-now', left) : null,
        h('div', 'sc-pop-foot', tp('Tap anywhere to close')));
      card.style.setProperty('--c', ev.color);
      pop = h('div', 'sc-pop', card);
      pop.addEventListener('click', (e) => { e.stopPropagation(); closePop(); lastKey = ''; render(); });
      box.append(pop);
      setTimeout(() => { if (pop?.isConnected && pop.contains(card)) { closePop(); lastKey = ''; render(); } }, 20_000);
    };

    const render = () => {
      const cal = D.calendar, now = Date.now();
      if (offset && now - navAt > BACK_TO_TODAY_MS) offset = 0;
      const days = o.days && o.days !== 'auto' ? Math.max(1, Math.min(7, +o.days || 1)) : autoDays(box.clientWidth);
      offset = Math.min(offset, AHEAD - days);
      const first = addDays(dayStart(now), offset);
      const cols = Array.from({ length: days }, (_, i) => addDays(first, i));
      const last = addDays(first, days);
      const calendars = chosenCalendars(cal?.calendars, cal?.events, only);
      const shown = new Set(calendars.map((c) => lc(c.name)));
      const evs = (cal?.events || []).filter((e) => e.end > first && e.start < last && shown.has(lc(e.calendar)));
      const key = JSON.stringify([cal?.updated, evs.map((e) => e.start + '|' + e.end + '|' + e.title + '|' + e.color).join(','),
        calendars, Math.floor(now / 60_000), box.clientWidth, box.clientHeight, offset, days, hour12()]);
      if (key === lastKey || pop) return; // an open event stays as it is; closing it redraws
      lastKey = key;
      if (!cal) { box.replaceChildren(h('div', 'empty', t('w.loading'))); return; }
      if (!calendars.length) {
        box.replaceChildren(h('div', 'w-head sc-head', h('span', 's-label', o.title || en('Calendar'))), h('div', 'empty', tp('Add a calendar in Settings › General')));
        return;
      }

      // the parts of the timed events on each day
      const perDay = cols.map((day, i) => {
        const end = cols[i + 1] ?? last;
        const timed = [];
        for (const ev of evs) if (!ev.allDay && ev.end > day && ev.start < end) timed.push({ ev, s: Math.max(ev.start, day), e: Math.min(ev.end, end) });
        return { day, timed: layoutDay(timed) };
      });

      // the hours shown: FROM–TO, widened for the events and for now on today
      let from = FROM, to = TO;
      for (const d of perDay) for (const s of d.timed) {
        from = Math.min(from, Math.floor(hourOf(s.s, d.day)));
        to = Math.max(to, Math.ceil(hourOf(s.e, d.day)));
      }
      if (offset === 0) { const nh = hourOf(now, cols[0]); from = Math.min(from, Math.floor(nh)); to = Math.max(to, Math.ceil(nh + 0.01)); }
      from = Math.max(0, from); to = Math.min(24, Math.max(to, from + 1));
      const span = to - from;
      const pct = (ms, day) => ((hourOf(ms, day) - from) / span) * 100;

      // header: title, the dates, the calendars, ‹ Today ›
      const fmtD = (ms, opts) => new Date(ms).toLocaleDateString(LOCALE, opts);
      const range = days === 1
        ? (offset === 0 ? `${t('time.today')} · ` : '') + fmtD(first, { weekday: 'short', day: 'numeric', month: 'short' })
        : `${fmtD(first, { weekday: 'short', day: 'numeric' })} – ${fmtD(addDays(last, -1), { weekday: 'short', day: 'numeric', month: 'short' })}`;
      const legend = h('div', 'sc-legend', ...calendars.map((c) => {
        const chip = h('span', 'sc-chip', h('i', 'sc-dot'), c.name);
        chip.style.setProperty('--c', c.color);
        return chip;
      }));
      const btn = (cls, label, dir, off, aria) => {
        const b = h('button', 'sc-nav ' + cls, label);
        b.type = 'button';
        b.disabled = off;
        if (aria) b.setAttribute('aria-label', aria);
        b.addEventListener('click', (e) => { e.stopPropagation(); go(dir, days); });
        return b;
      };
      const head = h('div', 'sc-head',
        h('span', 's-label sc-title', o.title || en('Calendar')),
        h('span', 'sc-range', range),
        legend,
        cal.errors?.length ? h('span', 'sc-err', tp('A calendar could not be read')) : null,
        h('div', 'sc-navs',
          btn('prev', '‹', -1, offset === 0, tp('Earlier days')),
          btn('today', t('time.today'), 0, offset === 0),
          btn('next', '›', 1, offset + days >= AHEAD, tp('Later days'))));

      // day names, then the all-day row (only with all-day events)
      const today = dayStart(now);
      const dayHead = h('div', 'sc-days', h('span', 'sc-gut'), ...perDay.map((d) => h('div', 'sc-dh' + (d.day === today ? ' today' : ''),
        h('span', 'sc-dw', fmtD(d.day, { weekday: 'short' })), h('span', 'sc-dn', fmtD(d.day, { day: 'numeric' })))));
      const allDay = layoutAllDay(evs, cols);
      let allDayRow = null;
      if (allDay.lanes.length) {
        const more = allDay.hidden.reduce((a, b) => a + b, 0);
        allDayRow = h('div', 'sc-allday', h('span', 'sc-gut sc-gl', more ? tpv('+{n} more', { n: more }) : tp('All day')));
        allDayRow.style.setProperty('--lanes', String(allDay.lanes.length));
        allDay.lanes.forEach((lane, row) => lane.forEach(({ ev, from: a, to: b }) => {
          const chip = h('div', 'sc-ad', ev.title || tp('(No title)'));
          chip.style.setProperty('--c', ev.color);
          chip.style.gridColumn = `${a + 2} / span ${b - a + 1}`;
          chip.style.gridRow = String(row + 1);
          chip.addEventListener('click', (e) => { e.stopPropagation(); showEvent(ev); });
          allDayRow.append(chip);
        }));
      }

      // the grid: hour lines and labels, one column per day with its events, and the now line
      const gutter = h('div', 'sc-gut sc-hours');
      const lines = h('div', 'sc-lines');
      for (let H = from; H <= to; H++) {
        const top = ((H - from) / span) * 100;
        const line = h('i', 'sc-line');
        line.style.top = top + '%';
        lines.append(line);
        if (H < to) {
          const lab = h('span', 'sc-hl' + (H === from ? ' first' : ''), hourLabel(H));
          lab.style.top = top + '%';
          gutter.append(lab);
        }
      }
      const colEls = perDay.map((d) => {
        const col = h('div', 'sc-col' + (d.day === today ? ' today' : ''));
        for (const seg of d.timed) {
          const ev = seg.ev;
          const top = pct(seg.s, d.day), height = Math.max(pct(seg.e, d.day) - top, 0);
          const short = seg.e - seg.s < SHORT_MS;
          const el = h('div', 'sc-ev' + (seg.e <= now ? ' past' : '') + (short ? ' short' : '') + (seg.level ? ' lifted' : ''),
            h('b', 'sc-ev-t', ev.title || tp('(No title)')),
            h('span', 'sc-ev-m', short ? hm(ev.start) : `${hm(ev.start)} – ${hm(ev.end)}`),
            seg.e - seg.s >= PLACE_MS && o.location !== false && ev.location ? h('span', 'sc-ev-l', ev.location) : null);
          el.style.setProperty('--c', ev.color);
          el.style.setProperty('--lv', String(Math.min(seg.level, 3)));
          el.style.top = top + '%';
          el.style.height = height + '%';
          el.style.zIndex = String(2 + seg.level);
          el.addEventListener('click', (e) => { e.stopPropagation(); showEvent(ev); });
          col.append(el);
        }
        if (d.day === today && now >= d.day + from * 36e5 && now <= d.day + to * 36e5) {
          const nowLine = h('i', 'sc-now');
          nowLine.style.top = pct(now, d.day) + '%';
          col.append(nowLine);
        }
        return col;
      });
      const inner = h('div', 'sc-inner', gutter, h('div', 'sc-cols', lines, ...colEls));
      const body = h('div', 'sc-body', inner);
      box.style.setProperty('--sc-days', String(days));
      const keep = scroller?.scrollTop ?? 0;
      box.replaceChildren(head, dayHead, allDayRow, body);
      scroller = body;
      // a short screen: the hours keep a readable height and scroll, opening an hour before now (or the first event)
      const tall = span * MIN_HOUR_PX;
      if (body.clientHeight && body.clientHeight < tall) {
        inner.style.height = tall + 'px';
        const view = `${first}|${days}|${from}|${to}`;
        if (view !== scrolledFor) {
          scrolledFor = view;
          const firstEvent = Math.min(...perDay.flatMap((d) => d.timed.map((s) => hourOf(s.s, d.day))), to);
          const at = offset === 0 ? hourOf(now, cols[0]) - 1 : firstEvent - 0.5;
          body.scrollTop = Math.max(0, (at - from) * MIN_HOUR_PX);
        } else body.scrollTop = keep;
      }
    };
    return { update: render };
  },
};
