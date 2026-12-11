// The house's energy from a Tesla Powerwall gateway (the agent's PowerwallMonitor, GET /api/energy): three widgets.
//  - energy-flow ("Home energy"): solar, home, Powerwall and grid around the gateway, with dots running the way the
//    power flows; four tiles instead when the widget is small.
//  - energy-today ("Energy today"): the day's solar and where it went, home use, import, export, net grid usage and
//    how self-powered the home was; a short list when small.
//  - powerwall: the charge with the backup reserve, charging or discharging power, the time to full or empty, the mode.
// They share one request every 5 s while any of them is on a page; the panel paused or offline asks nothing.
import { D, api, anyNeeds, bridge, emit, fmtClock, h, haptic, idle, online, toast, tp, tpv } from '../main.js';
import { W } from '../registry.js';

const POLL_MS = 5000;
const FLOWING = 50; // W: below this a path counts as idle, as the Tesla app shows it
const C = { solar: '#facc15', home: '#60a5fa', battery: '#34d399', grid: '#c4c4cc', import: '#60a5fa', export: '#facc15', err: '#f87171' };

// ---------------------------------------------------------------- the shared request

let timer = null;
async function poll() {
  if (!anyNeeds('energy')) { clearInterval(timer); timer = null; return; }
  if (!online || idle()) return;
  try { D.energy = await api('/energy', 'GET', 4000); }
  catch (_) { D.energy = { ...(D.energy || {}), connected: false, error: tp('The computer did not answer.') }; }
  emit('energy');
}
function startPolling() {
  if (timer) return;
  timer = setInterval(poll, POLL_MS);
  setTimeout(poll, 0);
}

// ---------------------------------------------------------------- the widgets' two options

const TESLA_APP = 'com.teslamotors.tesla';

/** "Tesla red background" (a soft red wash, the red of Tesla's logo) and "Tap opens the Tesla app": both on unless off. */
function dress(box, o) {
  if (o?.red !== false) { box.classList.add('en-red'); box.style.setProperty('--c', '#ff8a8f'); }
  if (o?.tap === false || !bridge?.launchApp) return;
  box.classList.add('en-tap');
  box.addEventListener('click', () => {
    haptic();
    let ok = false;
    try { ok = bridge.launchApp(TESLA_APP) === true; } catch (_) { ok = false; }
    if (!ok) toast(tp('Could not open the Tesla app'), 'err');
  });
}

// ---------------------------------------------------------------- formatting

const kw = (w) => (Math.abs(w || 0) < FLOWING ? '0' : (Math.abs(w) / 1000).toFixed(1));
const kwh = (wh) => ((wh || 0) / 1000).toFixed(1);
const pct = (n) => String(Math.round(n));
const dur = (hours) => {
  const m = Math.max(1, Math.round(hours * 60));
  return m < 60 ? tpv('{m} min', { m }) : m % 60 ? tpv('{h} h {m} min', { h: Math.floor(m / 60), m: m % 60 }) : tpv('{h} h', { h: m / 60 });
};
const clock = (ms) => { const d = new Date(ms); return fmtClock(d.getHours(), d.getMinutes()).toLowerCase(); };
const num = (value, unit) => h('span', 'en-num', value, unit ? h('small', null, (unit === '%' ? '' : ' ') + unit) : null);

// what the widget says instead of figures: not set up, still loading, or the gateway's own error
function problem(d) {
  if (!d) return tp('Loading…');
  if (d.configured === false) return tp('Set the gateway in Settings › General › Tesla Powerwall.');
  if (!d.connected) return d.error || tp('Connecting to the gateway…');
  return null;
}

function selfPowered(homeW, gridW) {
  if (homeW < FLOWING) return 100;
  return Math.max(0, Math.min(100, (1 - Math.max(0, gridW) / homeW) * 100));
}

const SVG = 'http://www.w3.org/2000/svg';
function s(tag, attrs, ...kids) {
  const e = document.createElementNS(SVG, tag);
  for (const [k, v] of Object.entries(attrs || {})) if (v != null) e.setAttribute(k, v);
  for (const k of kids.flat()) if (k != null) e.append(k.nodeType ? k : String(k));
  return e;
}
const ICON = {
  solar: 'M12 8a4 4 0 1 0 0 8a4 4 0 1 0 0-8z M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4',
  night: 'M20 14.5A8 8 0 1 1 9.5 4a6.5 6.5 0 0 0 10.5 10.5z',
  home: 'M3 10.5 12 3l9 7.5 M5 9.5V20a1 1 0 0 0 1 1h4v-6h4v6h4a1 1 0 0 0 1-1V9.5',
  battery: 'M8.5 3h7A2.5 2.5 0 0 1 18 5.5v13a2.5 2.5 0 0 1-2.5 2.5h-7A2.5 2.5 0 0 1 6 18.5v-13A2.5 2.5 0 0 1 8.5 3z M9.5 6.5h5 M12.6 10.5l-2.1 3.2h3l-2.1 3.3',
  grid: 'M8 22 12 2l4 20 M5 7h14 M6.5 12h11 M9.2 16.5h5.6',
  alert: 'M12 3 2 20h20z M12 10v4M12 17v.01',
};
function icon(name, size, color) {
  const svg = s('svg', { width: size, height: size, viewBox: '0 0 24 24', fill: 'none', stroke: color, 'stroke-width': 1.8, 'stroke-linecap': 'round', 'stroke-linejoin': 'round', 'aria-hidden': 'true' });
  svg.append(s('path', { d: ICON[name] }));
  return svg;
}
const isNight = () => { const hr = new Date().getHours(); return hr < 6 || hr >= 18; };

// the header's grid state: connected, outage (with how long), or in between
function gridChip(d) {
  if (d.grid === 'outage') {
    const since = d.outageSince ? ' · ' + dur((Date.now() - d.outageSince) / 3.6e6) : '';
    return h('span', 'en-chip en-chip-bad', icon('alert', 12, 'currentColor'), tp('Grid outage') + since);
  }
  if (d.grid === 'connected') return h('span', 'en-chip en-chip-ok', h('i', 'en-dot'), tp('Grid connected'));
  return h('span', 'en-chip en-chip-warn', tp('Grid: checking'));
}

function head(label, right) {
  return h('div', 'w-head en-head', h('span', 's-label', tp(label)), h('span', 'en-head-r', right));
}

// ---------------------------------------------------------------- Home energy (the power flow)

// the diagram's drawing, in its own units; the SVG scales it to the widget
const HUB = [320, 210];
const NODE = { solar: [320, 66], battery: [320, 354], grid: [92, 210], home: [548, 210] };
// each path drawn in the direction its power usually flows; "rev" runs the dots the other way
const PATHS = {
  solar: 'M320 98 L320 198',
  home: 'M332 210 L516 210',
  battery: 'M320 222 L320 322',
  grid: 'M308 210 L124 210',
};

W['energy-flow'] = {
  needs: ['energy'],
  create(box, { o } = {}) {
    box.classList.add('en-w', 'en-flow');
    box.style.setProperty('--c', 'var(--accent, #2dd4bf)');
    dress(box, o);
    startPolling();
    const right = h('span');
    const msg = h('div', 'empty en-msg');
    // the diagram (a tall enough widget) and the tiles (a small one): both are kept, the CSS shows one
    const svg = s('svg', { class: 'en-svg', viewBox: '0 0 640 420', preserveAspectRatio: 'xMidYMid meet', role: 'img' });
    const tiles = h('div', 'en-tiles');
    const foot = h('div', 'en-foot');
    box.append(head('Home energy', right), msg, h('div', 'en-stage', svg, tiles), foot);
    return {
      update() {
        const d = D.energy;
        const why = problem(d);
        box.classList.toggle('en-off', !!why);
        msg.textContent = why || '';
        if (why) { right.replaceChildren(); return; }
        right.replaceChildren(gridChip(d));
        const outage = d.grid === 'outage';
        const solarIdle = d.solarW < FLOWING;
        const bat = d.batteryW; // + discharging, - charging
        const grid = d.gridW; // + importing, - exporting
        const pctTxt = d.batteryPct != null ? ' · ' + pct(d.batteryPct) + '%' : '';
        const nodes = {
          solar: { color: C.solar, icon: solarIdle && isNight() ? 'night' : 'solar', value: kw(d.solarW), label: solarIdle ? (isNight() ? tp('Solar · night') : tp('Solar · idle')) : tp('Solar · producing'), dim: solarIdle },
          home: { color: C.home, icon: 'home', value: kw(d.homeW), label: tp('Home · using') },
          battery: { color: C.battery, icon: 'battery', value: kw(bat), label: (bat <= -FLOWING ? tp('Powerwall · charging') : bat >= FLOWING ? tp('Powerwall · discharging') : tp('Powerwall · idle')) + pctTxt },
          grid: outage
            ? { color: C.err, icon: 'grid', value: tp('Down'), unit: '', label: d.outageSince ? tpv('Grid · since {t}', { t: clock(d.outageSince) }) : tp('Grid · down'), bad: true }
            : { color: C.grid, icon: 'grid', value: kw(grid), label: grid >= FLOWING ? tp('Grid · importing') : grid <= -FLOWING ? tp('Grid · exporting') : tp('Grid · idle') },
        };
        // which way each path runs, and whether it runs at all
        const flow = {
          solar: d.solarW >= FLOWING ? 'fwd' : null,
          home: d.homeW >= FLOWING ? 'fwd' : null,
          battery: bat <= -FLOWING ? 'fwd' : bat >= FLOWING ? 'rev' : null,
          grid: outage ? null : grid <= -FLOWING ? 'fwd' : grid >= FLOWING ? 'rev' : null,
        };
        drawDiagram(svg, nodes, flow, outage, d);
        drawTiles(tiles, d, nodes);
        const sp = selfPowered(d.homeW, d.gridW);
        foot.replaceChildren(
          h('span', null, tp('Self-powered right now') + ' ', h('b', null, pct(sp) + '%')),
          d.today ? h('span', null, ' · ' + tpv('{n} kWh of solar today', { n: kwh(d.today.solarWh) })) : null);
        box.classList.toggle('en-outage', outage);
      },
    };
  },
};

function drawDiagram(svg, nodes, flow, outage, d) {
  const kids = [];
  for (const [k, path] of Object.entries(PATHS)) {
    kids.push(s('path', { d: path, class: 'en-track' + (k === 'grid' && outage ? ' en-track-down' : '') }));
    if (flow[k]) kids.push(s('path', { d: path, class: 'en-run' + (flow[k] === 'rev' ? ' rev' : ''), stroke: nodes[k].color }));
  }
  kids.push(s('circle', { cx: HUB[0], cy: HUB[1], r: 10, class: 'en-hub' }));
  for (const [k, n] of Object.entries(nodes)) {
    const [x, y] = NODE[k];
    const g = s('g', { class: 'en-node' + (n.dim ? ' dim' : '') });
    g.append(s('circle', { cx: x, cy: y, r: 30, fill: n.color, 'fill-opacity': n.dim ? 0.05 : 0.13, stroke: n.color, 'stroke-opacity': n.dim ? 0.25 : 0.6, 'stroke-width': 1.5 }));
    const ic = s('g', { transform: `translate(${x - 14} ${y - 14}) scale(${28 / 24})` });
    ic.append(s('path', { d: ICON[n.icon], fill: 'none', stroke: n.color, 'stroke-opacity': n.dim ? 0.6 : 1, 'stroke-width': 1.8, 'stroke-linecap': 'round', 'stroke-linejoin': 'round' }));
    g.append(ic);
    // solar and Powerwall: the figures beside the circle; grid and home: under it
    const side = k === 'solar' || k === 'battery';
    const tx = side ? x + 46 : x, ty = side ? y + 2 : y + 70, anchor = side ? 'start' : 'middle';
    const unit = n.unit ?? 'kW';
    g.append(s('text', { x: tx, y: ty, 'text-anchor': anchor, class: 'en-val' + (n.bad ? ' bad' : '') + (n.dim ? ' dim' : '') },
      n.value, unit ? s('tspan', { class: 'en-unit' }, ' ' + unit) : null));
    g.append(s('text', { x: tx, y: ty + 24, 'text-anchor': anchor, class: 'en-lbl' }, n.label));
    kids.push(g);
  }
  svg.replaceChildren(...kids);
  svg.setAttribute('aria-label', tpv('Solar {s} kW, home {h} kW, Powerwall {b} kW, grid {g} kW', { s: kw(d.solarW), h: kw(d.homeW), b: kw(d.batteryW), g: kw(d.gridW) }));
}

function drawTiles(tiles, d, nodes) {
  const tile = (k, value, unit, label) => h('div', 'en-tile', icon(nodes[k].icon, 20, nodes[k].color), num(value, unit), h('span', 'en-tile-l', label));
  const bat = d.batteryW;
  tiles.replaceChildren(
    tile('solar', kw(d.solarW), 'kW', nodes.solar.label.replace(/^[^·]*· /, '')),
    tile('home', kw(d.homeW), 'kW', tp('Using')),
    tile('battery', d.batteryPct != null ? pct(d.batteryPct) : '—', '%', bat <= -FLOWING ? tpv('Charging {n} kW', { n: kw(bat) }) : bat >= FLOWING ? tpv('Discharging {n} kW', { n: kw(bat) }) : tp('Idle')),
    d.grid === 'outage' ? tile('grid', tp('Down'), '', tp('Outage')) : tile('grid', kw(d.gridW), 'kW', nodes.grid.label.replace(/^[^·]*· /, '')));
}

// ---------------------------------------------------------------- Energy today

W['energy-today'] = {
  needs: ['energy'],
  create(box, { o } = {}) {
    box.classList.add('en-w', 'en-today');
    box.style.setProperty('--c', 'var(--accent, #2dd4bf)');
    dress(box, o);
    startPolling();
    const right = h('span', 'en-muted');
    const msg = h('div', 'empty en-msg');
    const body = h('div', 'en-body');
    box.append(head('Today', right), msg, body);
    return {
      update() {
        const d = D.energy;
        const why = problem(d) || (d && !d.today ? tp('Counting since the gateway was reached…') : null);
        box.classList.toggle('en-off', !!why);
        msg.textContent = why || '';
        if (why) { right.replaceChildren(); body.replaceChildren(); return; }
        const t = d.today;
        const now = new Date();
        const midnight = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime();
        right.textContent = t.since && t.since - midnight > 10 * 60_000
          ? tpv('since {t}', { t: clock(t.since) })
          : now.toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short' });
        // where the solar went: what left for the grid, what charged the Powerwalls, the rest into the house
        const toGrid = Math.min(t.exportWh, t.solarWh);
        const toBattery = Math.min(t.chargeWh, t.solarWh - toGrid);
        const toHome = Math.max(0, t.solarWh - toGrid - toBattery);
        const self = t.homeWh > 0 ? Math.max(0, Math.min(100, (1 - t.importWh / t.homeWh) * 100)) : 100;
        const net = t.exportWh - t.importWh;
        const seg = (wh, color, cls) => { const e = h('i', 'en-seg ' + cls); e.style.flexGrow = String(Math.max(wh, 0)); e.style.background = color; return e; };
        const bar = h('div', 'en-bar', t.solarWh > 0 ? [seg(toHome, C.home, 'a'), seg(toBattery, C.battery, 'b'), seg(toGrid, C.grid, 'c')] : null);
        const legend = h('div', 'en-legend',
          h('span', null, h('i', 'en-key', '●'), tpv('Home {n}', { n: kwh(toHome) })),
          h('span', null, h('i', 'en-key b', '●'), tpv('Powerwall {n}', { n: kwh(toBattery) })),
          h('span', null, h('i', 'en-key c', '●'), tpv('Grid {n}', { n: kwh(toGrid) })));
        const stat = (value, unit, label) => h('div', 'en-stat', num(value, unit), h('span', 'en-stat-l', tp(label)));
        const netRow = h('div', 'en-net', h('span', 'en-muted', tp('Net grid usage')),
          h('span', 'en-net-v ' + (net >= 0 ? 'exp' : 'imp'),
            arrow(net >= 0), h('b', null, kwh(Math.abs(net)) + ' kWh'), h('span', 'en-muted', ' ' + (net >= 0 ? tp('exported') : tp('imported')))));
        // the short list a small widget shows instead of the bar and the four figures
        const row = (key, label, value) => h('div', 'en-row', h('span', 'en-muted', h('i', 'en-key ' + key, '●'), tp(label)), h('span', null, value));
        const list = h('div', 'en-list',
          row('s', 'Solar', kwh(t.solarWh) + ' kWh'),
          row('', 'Home used', kwh(t.homeWh) + ' kWh'),
          row(net >= 0 ? 's' : '', 'Net grid', (net >= 0 ? '↓ ' : '↑ ') + kwh(Math.abs(net)) + ' kWh'),
          row('c', 'Self-powered', pct(self) + '%'));
        body.replaceChildren(
          h('div', 'en-full',
            h('div', 'en-hero', num(kwh(t.solarWh), 'kWh'), h('span', 'en-muted', tp('solar produced'))),
            bar, legend, h('div', 'en-rule'),
            h('div', 'en-stats',
              stat(kwh(t.homeWh), 'kWh', 'Home used'), stat(pct(self), '%', 'Self-powered'),
              stat(kwh(t.importWh), 'kWh', 'Imported'), stat(kwh(t.exportWh), 'kWh', 'Exported')),
            netRow),
          list);
      },
    };
  },
};

function arrow(down) {
  const svg = s('svg', { width: 14, height: 14, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', 'stroke-width': 2.4, 'stroke-linecap': 'round', 'stroke-linejoin': 'round', 'aria-hidden': 'true' });
  svg.append(s('path', { d: down ? 'M12 4v16M5 13l7 7 7-7' : 'M12 20V4M5 11l7-7 7 7' }));
  return svg;
}

// ---------------------------------------------------------------- Powerwall

const MODES = { self_consumption: 'Self-powered', autonomous: 'Time-based control', backup: 'Backup only' };

W.powerwall = {
  needs: ['energy'],
  create(box, { o } = {}) {
    box.classList.add('en-w', 'en-pw');
    box.style.setProperty('--c', 'var(--accent, #2dd4bf)');
    dress(box, o);
    startPolling();
    const right = h('span', 'en-muted');
    const msg = h('div', 'empty en-msg');
    const body = h('div', 'en-body');
    box.append(head('Powerwall', right), msg, body);
    return {
      update() {
        const d = D.energy;
        const why = problem(d) || (d && d.batteryPct == null ? tp('Waiting for the Powerwalls…') : null);
        box.classList.toggle('en-off', !!why);
        msg.textContent = why || '';
        if (why) { right.replaceChildren(); body.replaceChildren(); return; }
        const cap = d.capacityWh, left = d.remainingWh, w = d.batteryW, outage = d.grid === 'outage';
        right.textContent = [d.batteries ? (d.batteries === 1 ? tp('1 Powerwall') : tpv('{n} Powerwalls', { n: d.batteries })) : null,
          cap ? kwh(cap) + ' kWh' : null].filter(Boolean).join(' · ');
        const reserve = d.reservePct;
        const fill = h('i', 'en-fill'); fill.style.width = Math.max(0, Math.min(100, d.batteryPct)) + '%';
        const mark = reserve != null ? h('i', 'en-mark') : null;
        if (mark) mark.style.left = `calc(${Math.max(0, Math.min(100, reserve))}% - 1px)`;
        const state = w <= -FLOWING ? 'charging' : w >= FLOWING ? 'discharging' : 'idle';
        // the time to full or to empty at the present rate; a discharge outside an outage stops at the reserve
        let when = null;
        if (state === 'charging' && cap && left != null) when = [tp('Full in'), dur(Math.max(0, cap - left) / Math.abs(w))];
        if (state === 'discharging' && cap && left != null) {
          const usable = outage || reserve == null ? left : Math.max(0, left - (reserve / 100) * cap);
          const hours = usable / w;
          when = hours > 24 ? [tp('Lasts'), tp('over a day')] : [tp('Lasts until'), tpv('about {t}', { t: clock(Date.now() + hours * 3.6e6) })];
        }
        const kv = (k, v, cls) => h('div', 'en-kv', h('span', 'en-muted', k), h('span', cls || null, v));
        body.replaceChildren(
          h('div', 'en-pw-main',
            h('div', 'en-pct', num(pct(d.batteryPct), '%')),
            h('div', 'en-batt', fill, mark),
            h('div', 'en-cap en-muted', reserve != null ? tpv('Backup reserve {n}%', { n: pct(reserve) }) : '',
              h('span', 'en-cap-now', state === 'idle' ? tp('Idle') : tpv(state === 'charging' ? 'Charging {n} kW' : 'Discharging {n} kW', { n: kw(w) })))),
          h('div', 'en-pw-side',
            kv(state === 'charging' ? tp('Charging') : state === 'discharging' ? tp('Discharging') : tp('Power'), state === 'idle' ? tp('Idle') : kw(w) + ' kW', state === 'idle' ? null : 'en-good'),
            when ? kv(when[0], when[1]) : null,
            kv(tp('Mode'), outage ? tp('Backup (outage)') : tp(MODES[d.mode] || d.mode || '—'), outage ? 'en-bad' : null)));
      },
    };
  },
};
