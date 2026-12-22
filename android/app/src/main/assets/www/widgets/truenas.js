import { agentClock, ago, api, degUnit, fmtDur, fmtRate, h, pcDeg, t, tp } from '../main.js';
import { W } from '../registry.js';
import { every } from './helpers.js';

// ---------------------------------------------------------------- NAS: a TrueNAS or Unraid server's overview or its pools
// The agent reads each server (Settings › General › NAS servers) through its API, read-only, only while this widget shows
// it, and the widget reads /api/truenas: the servers' names and types, the connections' states and what each server last
// said, never an address, a user, a key or a serial number. The type picks the drawing. Show picks the view: the overview
// (uptime and health; a TrueNAS server's CPU, memory and network, an Unraid server's space, alerts and disks), the pools
// (space, layout, errors, the last scrub or parity check), the alerts, the disks (their temperatures as the server keeps
// them: nothing here wakes a disk) or, for Unraid, the Docker containers.

const ERRORS = ['network', 'notLocal', 'auth', 'expired', 'role', 'pinChanged', 'tls', 'notTrueNas', 'version', 'config'];
/** An Unraid server has its own words where the two differ (its key, its role, its API, its Strict mode). */
const UNRAID_ERRORS = ['network', 'auth', 'role', 'notUnraid', 'strict', 'config'];
const err = (kind, type) => {
  const k = ['dns', 'refused', 'timeout'].includes(kind) ? 'network' : kind;
  if (type === 'unraid' && UNRAID_ERRORS.includes(k)) return t('w.truenas.unraid.err.' + k);
  return t('w.truenas.err.' + (ERRORS.includes(k) ? k : 'other'));
};

/** Bytes as TrueNAS shows them, in powers of 1024. */
function size(b) {
  if (b == null) return '—';
  const units = [['TB', 2 ** 40], ['GB', 2 ** 30], ['MB', 2 ** 20]];
  for (const [unit, n] of units) if (b >= n) return (b / n).toFixed(b / n >= 100 ? 0 : 1) + ' ' + tp(unit);
  return Math.round(b / 1024) + ' ' + tp('KB');
}

const pct = (used, total) => (used != null && total > 0 ? Math.max(0, Math.min(100, Math.round(used / total * 100))) : null);
/** A pool that needs a look: not ONLINE, unhealthy or warned about. */
const trouble = (p) => p.healthy === false || p.warning === true || (p.status && p.status !== 'ONLINE');
/** A pool with no status and no health: neither healthy nor in trouble (warning: false says nothing of its health). */
const unknown = (p) => !p.status && p.healthy == null && p.warning !== true;
const tone = (p) => (unknown(p) ? 'unk' : !trouble(p) ? 'ok' : p.status === 'DEGRADED' || p.warning ? 'warn' : 'err');

/** A ring with the used share in its middle, built element by element. */
function ring(value, cls) {
  const NS = 'http://www.w3.org/2000/svg', r = 15.5, c = 2 * Math.PI * r, v = value ?? 0;
  const svg = document.createElementNS(NS, 'svg');
  svg.setAttribute('viewBox', '0 0 36 36');
  for (const [part, dash] of [['tn-track', null], ['tn-fill', (c * v / 100).toFixed(2) + ' ' + c.toFixed(2)]]) {
    const circle = document.createElementNS(NS, 'circle');
    for (const [k, x] of [['cx', 18], ['cy', 18], ['r', r], ['class', part]]) circle.setAttribute(k, String(x));
    if (dash) circle.setAttribute('stroke-dasharray', dash);
    svg.append(circle);
  }
  const el = h('div', 'tn-ring ' + cls);
  el.append(svg, h('b', null, value == null ? '—' : value + '%'));
  return el;
}

function head(s, title, status) {
  const el = h('div', 'kp-head', h('span', 'mq-dot'), h('b', 'kp-name', title),
    h('span', 'kp-status', s.state === 'connected' ? status : s.state === 'error' ? t('w.offline')
      : s.state === 'connecting' ? t('panel.connecting') : t('w.klipper.off')));
  el.classList.add(s.state);
  return el;
}

/** The scan's line: a scrub or resilver under way, else when the last scrub finished. */
function scan(x) {
  if (!x) return null;
  if (x.state === 'SCANNING') return t(x.function === 'RESILVER' ? 'w.truenas.resilvering' : 'w.truenas.scrubbing', { pct: x.percent ?? 0 });
  if (x.function === 'SCRUB' && x.end) return t('w.truenas.scrubbed', { when: ago(x.end) });
  return null;
}

function meter(cls, label, value, sub) {
  return h('div', 'tn-meter ' + cls, h('span', 'tn-k', label), h('b', 'tn-v', value), h('span', 'tn-s', sub || ' '));
}

function overview(s) {
  const info = s.info || {};
  // the uptime counts on from when the agent read it, on the agent's clock
  const up = info.uptimeSec != null ? info.uptimeSec * 1000 + Math.max(0, agentClock() - (info.uptimeAt || agentClock())) : null;
  const rows = [head(s, info.hostname || s.name, info.version || '')];
  if (s.state === 'error') rows.push(h('div', 'st-error', err(s.errorKind, s.type)));
  if (s.state !== 'connected' && !s.info) return h('div', 'kp-card tn-card', ...rows);
  if (up != null) rows.push(h('div', 'kp-info', t('w.truenas.up', { dur: fmtDur(up) })));
  // the boot pool counts too: a degraded boot disk needs a look as much as a data pool, also on a server with no other
  // a pool whose state is unknown is named as such: the pill says healthy only when every pool is
  const pools = [...(s.pools || []), ...(s.boot ? [{ ...s.boot, name: t('w.truenas.boot') }] : [])];
  if (pools.length) {
    const bad = pools.filter((p) => !unknown(p) && trouble(p)), unk = pools.filter(unknown);
    const names = (list) => list.map((p) => p.name).join(', ');
    const cls = bad.length ? (bad.some((p) => tone(p) === 'err') ? 'err' : 'warn') : unk.length ? 'unk' : 'ok';
    const text = bad.length ? t('w.truenas.attention', { names: names(bad) }) : unk.length ? t('w.truenas.unknown', { names: names(unk) }) : t('w.truenas.healthy');
    rows.push(h('div', 'tn-health ' + cls, h('span', 'mq-dot'), h('span', null, text)));
  }
  const live = s.live || {};
  const mem = live.memTotal && live.memAvailable != null ? pct(live.memTotal - live.memAvailable, live.memTotal) : null;
  const [rx, rxUnit] = fmtRate(live.rx), [tx, txUnit] = fmtRate(live.tx);
  rows.push(h('div', 'tn-meters',
    meter('cpu', t('w.truenas.cpu'), live.cpu != null ? Math.round(live.cpu) + '%' : '—', live.cpuTemp != null ? pcDeg(live.cpuTemp) + '°' : null),
    meter('ram', t('w.truenas.memory'), mem != null ? mem + '%' : '—', live.arc != null ? t('w.truenas.arc', { size: size(live.arc) }) : null),
    meter('net', t('w.truenas.network'), live.rx != null ? '↓ ' + rx + ' ' + rxUnit : '—', live.tx != null ? '↑ ' + tx + ' ' + txUnit : null)));
  return h('div', 'kp-card tn-card', ...rows);
}

function pool(p, small) {
  const used = pct(p.used, p.size);
  const layout = p.disks > 1 ? t('w.truenas.disks', { layout: p.layout || '', n: p.disks }) : p.layout === 'DISK' || p.disks === 1 ? t('w.truenas.single') : p.layout;
  const tag = h('span', 'tn-tag ' + tone(p), p.status || '?');
  const lines = small
    ? [h('div', 'tn-pool-name', h('b', null, p.name), tag), h('div', 'kp-info', t('w.truenas.usedOf', { used: size(p.used), total: size(p.size) }))]
    : [h('div', 'tn-pool-name', h('b', null, p.name), tag),
      h('div', 'tn-l1', t('w.truenas.usedOf', { used: size(p.used), total: size(p.size) })),
      h('div', 'kp-info', [layout, scan(p.scan)].filter(Boolean).join(' · '))];
  if (p.errors > 0) lines.push(h('div', 'st-error', t('w.truenas.errors', { n: p.errors })));
  return h('div', 'tn-pool' + (small ? ' small' : ''), ring(used, tone(p)), h('div', 'tn-pool-text', ...lines));
}

function pools(s) {
  const info = s.info || {};
  const rows = [head(s, info.hostname || s.name, info.version || '')];
  if (s.state === 'error') rows.push(h('div', 'st-error', err(s.errorKind, s.type)));
  const list = (s.pools || []).map((p) => pool(p, false));
  if (s.boot) list.push(pool({ ...s.boot, name: t('w.truenas.boot') }, true));
  if (list.length) rows.push(h('div', 'tn-pools', ...list));
  return h('div', 'kp-card tn-card', ...rows);
}

/** The head and the connection's error; the card itself when the server has not answered yet. */
function frame(s, status) {
  const info = s.info || {};
  const rows = [head(s, info.hostname || s.name, status)];
  if (s.state === 'error') rows.push(h('div', 'st-error', err(s.errorKind, s.type)));
  return rows;
}

const LEVEL = { EMERGENCY: 'err', ALERT: 'err', CRITICAL: 'err', ERROR: 'err', WARNING: 'warn' };

function alerts(s) {
  const list = s.alerts;
  const rows = frame(s, list?.length ? String(list.length) : '');
  if (s.state !== 'connected') return h('div', 'kp-card tn-card', ...rows);
  // connected without alerts: the key's role may not read them
  if (!list) rows.push(h('div', 'tn-note', t('w.truenas.err.role')));
  else if (!list.length) rows.push(h('div', 'tn-health ok', h('span', 'mq-dot'), h('span', null, t('w.truenas.noAlerts'))));
  else rows.push(h('div', 'tn-list', ...list.map((a) => h('div', 'tn-alert ' + (LEVEL[a.level] || 'info'), h('span', 'mq-dot'),
    h('div', 'tn-alert-text', h('span', 'tn-msg', a.text || a.klass || '?'), a.at ? h('span', 'kp-info', ago(a.at)) : null)))));
  return h('div', 'kp-card tn-card', ...rows);
}

/** Warm and hot for a disk of this type, in °C: spinning disks run cooler than SSDs, NVMe drives hotter. */
const LIMITS = { HDD: [45, 55], SSD: [60, 70], NVME: [70, 80] };

function disks(s) {
  const list = s.disks;
  const rows = frame(s, '');
  if (s.state !== 'connected') return h('div', 'kp-card tn-card', ...rows);
  if (!list) { rows.push(h('div', 'tn-note', t('w.truenas.err.role'))); return h('div', 'kp-card tn-card', ...rows); }
  if (!list.length) { rows.push(h('div', 'tn-note', t('w.truenas.noDisks'))); return h('div', 'kp-card tn-card', ...rows); }
  const deg = (c) => (c == null ? '—' : pcDeg(c) + degUnit());
  rows.push(h('div', 'tn-list', ...list.map((d) => {
    // TrueNAS calls an NVMe drive an SSD: its device name tells it apart
    const [warm, hot] = LIMITS[/^nvme/.test(d.name) ? 'NVME' : String(d.type || '').toUpperCase()] || LIMITS.SSD;
    const cls = d.temp == null ? 'unk' : d.temp >= hot ? 'err' : d.temp >= warm ? 'warn' : 'ok';
    const sub = [d.model, d.size ? size(d.size) : null].filter(Boolean).join(' · ');
    return h('div', 'tn-disk',
      h('div', 'tn-disk-text', h('div', 'tn-pool-name', h('b', null, d.name), d.pool ? h('span', 'tn-tag unk', d.pool) : null),
        sub ? h('div', 'kp-info', sub) : null),
      h('div', 'tn-temp ' + cls, h('b', null, deg(d.temp)),
        d.min != null && d.max != null ? h('span', 'kp-info', t('w.truenas.lastHour', { min: pcDeg(d.min), max: deg(d.max) })) : null));
  })));
  return h('div', 'kp-card tn-card', ...rows);
}

// ---------------------------------------------------------------- Unraid
// The array (when it has data disks: an Unraid 7 server can keep everything in pools), the pools, every disk, the unread
// warnings and alerts and the Docker containers. Sizes as Unraid shows them, in powers of 1000.

/** Bytes as Unraid shows them, in powers of 1000. */
function usize(b) {
  if (b == null) return '—';
  for (const [unit, n] of [['TB', 1e12], ['GB', 1e9], ['MB', 1e6]]) if (b >= n) return (b / n).toFixed(b / n >= 100 ? 0 : b / n >= 10 ? 1 : 2) + ' ' + tp(unit);
  return Math.round(b / 1000) + ' ' + tp('KB');
}

/** A share of a disk or pool that Unraid's own default calls critical. */
const FULL = 90;
const deg = (c) => (c == null ? '—' : pcDeg(c) + degUnit());
const DISK_WORDS = { DISK_DSBL: 'disabled', DISK_NP_DSBL: 'disabled', DISK_DSBL_NEW: 'disabled', DISK_NP_MISSING: 'missing', DISK_INVALID: 'invalid', DISK_WRONG: 'invalid' };
/** A disk's status in words when it needs a look; nothing for a healthy one. */
const diskWord = (status) => (DISK_WORDS[status] ? t('w.truenas.unraid.' + DISK_WORDS[status]) : status && status !== 'DISK_OK' && status !== 'DISK_NEW' ? status.replace(/^DISK_/, '') : null);

/**
 * The array's health from its parity and data disks: false when one is in trouble, null (unknown) when Unraid gave no
 * status for one, else true. They come first in the list, which never cuts them: an array has 30 disks at most.
 */
function arrayHealth(s) {
  const own = (s.disks || []).filter((d) => d.role !== 'pool');
  return own.some((d) => d.healthy === false) ? false : own.some((d) => d.healthy == null) ? null : true;
}

/** The array (only when it has data disks) and the pools, each with its space. */
function stores(s) {
  const a = s.array, list = [];
  if (a && a.disks > 0) list.push({ name: t('w.truenas.unraid.array'), used: a.used, size: a.size, healthy: arrayHealth(s) });
  return [...list, ...(s.pools || [])];
}

/**
 * What needs a look: a stopped array, a disk or a pool in trouble, a failed parity check (bad); a store almost full (warn).
 * Also the disks and pools whose health Unraid did not give (unk), which the Pools view shows grey: only a health that is
 * fully known reads as healthy.
 */
function unraidTrouble(s) {
  const a = s.array, disks = s.disks || [], bad = [], warn = [];
  if (a?.state && a.state !== 'STARTED' && !(a.state === 'NO_DATA_DISKS' && !a.disks)) bad.push(t('w.truenas.unraid.array'));
  for (const d of disks) if (d.healthy === false) bad.push(d.name);
  // a pool in trouble is named when none of its disks is: the list stops at 40 disks, the pools' disks coming last
  for (const p of s.pools || []) if (p.healthy === false && !disks.some((d) => d.pool === p.name && d.healthy === false)) bad.push(p.name);
  if (a?.parities > 0 && a.check && (a.check.status === 'FAILED' || a.check.errors > 0)) bad.push(t('w.truenas.unraid.parity'));
  for (const x of stores(s)) if ((pct(x.used, x.size) ?? 0) >= FULL) warn.push(x.name);
  // the same for an unknown health: each disk, and a pool when none of its disks is named
  const unk = disks.filter((d) => d.healthy == null).map((d) => d.name);
  for (const p of s.pools || []) if (p.healthy == null && !disks.some((d) => d.pool === p.name && d.healthy == null)) unk.push(p.name);
  return { bad, warn, unk };
}

const uHead = (s, status) => head(s, s.info?.hostname || s.name, status);
const uVersion = (s) => (s.info?.version ? 'Unraid ' + s.info.version : '');
function uFrame(s, status) {
  const rows = [uHead(s, status)];
  if (s.state === 'error') rows.push(h('div', 'st-error', err(s.errorKind, s.type)));
  return rows;
}
const card = (rows) => h('div', 'kp-card tn-card', ...rows);

function uOverview(s) {
  const info = s.info || {};
  const up = info.uptimeSec != null ? info.uptimeSec * 1000 + Math.max(0, agentClock() - (info.uptimeAt || agentClock())) : null;
  const rows = uFrame(s, uVersion(s));
  if (s.state !== 'connected' && !s.array) return card(rows);
  if (up != null) rows.push(h('div', 'kp-info', t('w.truenas.up', { dur: fmtDur(up) })));
  if (s.array || s.pools?.length) {
    // as for TrueNAS, the pill says healthy only when the health of every disk and pool is known
    const { bad, warn, unk } = unraidTrouble(s);
    const cls = bad.length ? 'err' : warn.length ? 'warn' : unk.length ? 'unk' : 'ok';
    const text = bad.length || warn.length ? t('w.truenas.attention', { names: [...bad, ...warn].join(', ') })
      : unk.length ? t('w.truenas.unknown', { names: unk.join(', ') })
      : t(s.array?.disks > 0 ? 'w.truenas.unraid.healthy' : 'w.truenas.healthy');
    rows.push(h('div', 'tn-health ' + cls, h('span', 'mq-dot'), h('span', null, text)));
  }
  const known = stores(s).filter((x) => x.used != null && x.size > 0);
  const used = known.reduce((n, x) => n + x.used, 0), size = known.reduce((n, x) => n + x.size, 0);
  const n = s.notices, alerts = n ? n.warning + n.alert : null;
  const disks = s.disks || [], down = disks.filter((d) => d.spinning === false).length;
  const temps = disks.map((d) => d.temp).filter((c) => c != null), hottest = temps.length ? Math.max(...temps) : null;
  rows.push(h('div', 'tn-meters',
    meter('space', t('w.truenas.unraid.space'), size ? pct(used, size) + '%' : '—', size ? t('w.truenas.usedOf', { used: usize(used), total: usize(size) }) : null),
    meter('alerts' + (n?.alert ? ' err' : n?.warning ? ' warn' : ''), t('w.truenas.unraid.alerts'), alerts != null ? String(alerts) : '—',
      n?.info ? t('w.truenas.unraid.info', { n: n.info }) : null),
    meter('disks', t('w.truenas.unraid.disks'), deg(hottest),
      !disks.length ? null : down ? t('w.truenas.unraid.spunDownOf', { n: down, total: disks.length }) : t('w.truenas.unraid.diskCount', { n: disks.length }))));
  return card(rows);
}

/** The parity check's line: under way, paused, or how the last one ended. */
function checkLine(c) {
  if (!c) return null;
  if (c.status === 'RUNNING') return t('w.truenas.unraid.checking', { pct: c.progress ?? 0 });
  if (c.status === 'PAUSED') return t('w.truenas.unraid.paused', { pct: c.progress ?? 0 });
  if (c.status === 'NEVER_RUN') return t('w.truenas.unraid.never');
  if (c.status === 'FAILED') return t('w.truenas.unraid.failed');
  if (c.ended) return t(c.status === 'CANCELLED' ? 'w.truenas.unraid.cancelled' : 'w.truenas.unraid.checked', { when: ago(c.ended) });
  return null;
}

/** One store's row: its ring, its name and tag, its space, what it is made of. */
function store(name, used, size, tag, tone, info, errors) {
  const lines = [h('div', 'tn-pool-name', h('b', null, name), h('span', 'tn-tag ' + tone, tag)),
    h('div', 'tn-l1', t('w.truenas.usedOf', { used: usize(used), total: usize(size) })),
    info ? h('div', 'kp-info', info) : null];
  if (errors > 0) lines.push(h('div', 'st-error', t('w.truenas.errors', { n: errors })));
  return h('div', 'tn-pool', ring(pct(used, size), tone), h('div', 'tn-pool-text', ...lines.filter(Boolean)));
}

const fullTone = (used, size, healthy) => (healthy === false ? 'err' : healthy == null ? 'unk' : (pct(used, size) ?? 0) >= FULL ? 'warn' : 'ok');

function uPools(s) {
  const rows = uFrame(s, uVersion(s));
  const a = s.array, list = [];
  if (a && a.disks > 0) {
    const healthy = a.state === 'STARTED' ? arrayHealth(s) : false;
    const tone = a.check?.status === 'FAILED' || a.check?.errors > 0 ? 'err' : fullTone(a.used, a.size, healthy);
    const info = [t('w.truenas.unraid.layout', { n: a.disks, p: a.parities }), a.parities > 0 ? checkLine(a.check) : null].filter(Boolean).join(' · ');
    list.push(store(t('w.truenas.unraid.array'), a.used, a.size, a.state || '?', tone, info, a.parities > 0 ? a.check?.errors : null));
  }
  for (const p of s.pools || []) {
    const tag = p.healthy === false ? diskWord(p.status) || '!' : p.healthy ? 'OK' : '?';
    list.push(store(p.name, p.used, p.size, tag, fullTone(p.used, p.size, p.healthy),
      p.disks > 1 ? t('w.truenas.unraid.diskCount', { n: p.disks }) : t('w.truenas.single'), p.errors));
  }
  if (list.length) rows.push(h('div', 'tn-pools', ...list));
  else if (s.state === 'connected') rows.push(h('div', 'tn-note', t('w.truenas.noDisks')));
  return card(rows);
}

function uAlerts(s) {
  const list = s.alerts;
  const rows = uFrame(s, list?.length ? String(list.length) : '');
  if (s.state !== 'connected') return card(rows);
  // connected without the alerts: the notifications did not answer. The role is named only when the agent says it was
  // the cause; any other failure gets the general text
  if (!list) rows.push(h('div', 'tn-note', err(s.unanswered?.notifications === 'role' ? 'role' : 'other', 'unraid')));
  else if (!list.length) rows.push(h('div', 'tn-health ok', h('span', 'mq-dot'), h('span', null, t('w.truenas.noAlerts'))));
  else rows.push(h('div', 'tn-list', ...list.map((a) => h('div', 'tn-alert ' + (a.level === 'ALERT' ? 'err' : 'warn'), h('span', 'mq-dot'),
    h('div', 'tn-alert-text', h('span', 'tn-msg', a.subject || a.text || '?'),
      h('span', 'kp-info', [a.subject ? a.text : null, a.at ? ago(a.at) : null].filter(Boolean).join(' · ')))))));
  return card(rows);
}

function uDisks(s) {
  const list = s.disks;
  const rows = uFrame(s, '');
  if (s.state !== 'connected') return card(rows);
  if (!list?.length) { rows.push(h('div', 'tn-note', t('w.truenas.noDisks'))); return card(rows); }
  rows.push(h('div', 'tn-list', ...list.map((d) => {
    const [warm, hot] = d.rotational === false ? LIMITS.SSD : LIMITS.HDD;
    const cls = d.healthy === false ? 'err' : d.temp == null ? 'unk' : d.temp >= hot ? 'err' : d.temp >= warm ? 'warn' : 'ok';
    const word = diskWord(d.status);
    // a pool's other devices carry its name ("cache2" in "cache"); a device that is the whole pool needs no tag
    const tag = word ? h('span', 'tn-tag err', word) : d.pool && d.pool !== d.name ? h('span', 'tn-tag unk', d.pool) : null;
    const sub = [d.size ? usize(d.size) : null, d.spinning === false ? t('w.truenas.unraid.spunDown') : null,
      d.errors > 0 ? t('w.truenas.errors', { n: d.errors }) : null].filter(Boolean).join(' · ');
    return h('div', 'tn-disk',
      h('div', 'tn-disk-text', h('div', 'tn-pool-name', h('b', null, d.name), tag), sub ? h('div', 'kp-info', sub) : null),
      h('div', 'tn-temp ' + cls, h('b', null, deg(d.temp))));
  })));
  return card(rows);
}

/** Trouble first: unhealthy, then stopped though set to start on its own, then paused; then running, then stopped. */
const rank = (c) => (c.healthy === false ? 0 : c.state === 'EXITED' && c.autoStart ? 1 : c.state === 'PAUSED' ? 2 : c.state === 'RUNNING' ? 3 : 4);

function uDocker(s) {
  const list = s.docker;
  const rows = uFrame(s, list ? list.filter((c) => c.state === 'RUNNING').length + '/' + list.length : '');
  if (s.state !== 'connected') return card(rows);
  // the same for Docker: the role when the agent says so, else Docker did not answer (or is off)
  if (!list) { rows.push(h('div', 'tn-note', s.unanswered?.docker === 'role' ? err('role', 'unraid') : t('w.truenas.unraid.noDocker'))); return card(rows); }
  if (!list.length) { rows.push(h('div', 'tn-note', t('w.truenas.unraid.noContainers'))); return card(rows); }
  rows.push(h('div', 'tn-list', ...[...list].sort((a, b) => rank(a) - rank(b) || a.name.localeCompare(b.name)).map((c) => {
    const cls = ['err', 'warn', 'warn', 'ok', 'off'][rank(c)];
    const sub = [t(c.state === 'RUNNING' ? 'w.truenas.unraid.running' : c.state === 'PAUSED' ? 'w.truenas.unraid.pausedState' : 'w.truenas.unraid.stopped'),
      c.healthy === false ? t('w.truenas.unraid.unhealthy') : null, c.state === 'EXITED' && c.autoStart ? t('w.truenas.unraid.autostart') : null];
    return h('div', 'tn-alert ' + cls, h('span', 'mq-dot'),
      h('div', 'tn-alert-text', h('span', 'tn-msg', c.name), h('span', 'kp-info', sub.filter(Boolean).join(' · '))));
  })));
  return card(rows);
}

W.truenas = {
  needs: ['tick'],
  create(box, { o }) {
    let data = null, failed = false, okAt = 0, lastKey = '';
    const load = () => api('/truenas', 'GET', 5000).then((r) => { data = r; failed = false; }, () => { failed = true; });
    const render = () => {
      // the times of the answer and of each read change on every poll: the minute stands in for them, so an unchanged
      // server is not rebuilt every 5 s, and the uptime and the scrub's age still move on
      const key = JSON.stringify([data, failed, o.show, o.server, Math.floor(Date.now() / 60000)],
        (k, v) => (k === 'at' || k === 'updated' || k === 'uptimeAt' ? undefined : v));
      if (key === lastKey) return;
      lastKey = key;
      if (!data) { box.replaceChildren(h('div', 'empty', t(failed ? 'w.unavailable' : 'w.loading'))); return; }
      if (!data.enabled) { box.replaceChildren(h('div', 'empty', t('w.truenas.turnOn'))); return; }
      const servers = data.servers || [];
      const want = String(o.server || '').trim().toLowerCase();
      const s = want ? servers.find((x) => x.name.toLowerCase() === want) : servers[0];
      if (!s) { box.replaceChildren(h('div', 'empty', t(want ? 'w.truenas.notFound' : 'w.truenas.none'))); return; }
      // the type picks the drawing; Docker is an Unraid view, and anything else a view does not know is the overview
      const view = s.type === 'unraid'
        ? { pools: uPools, alerts: uAlerts, disks: uDisks, docker: uDocker }[o.show]?.(s) || uOverview(s)
        : { pools, alerts, disks }[o.show]?.(s) || overview(s);
      // a request that failed keeps the last answer on screen, and says how old it is
      box.replaceChildren(...[failed && okAt ? h('div', 'st-error', t('w.klipper.stale', { age: ago(okAt) })) : null, view].filter(Boolean));
    };
    const tick = every(5000, async () => { await load(); if (data && !failed) okAt = Date.now(); render(); });
    return { update: () => { tick(); render(); } };
  },
};
