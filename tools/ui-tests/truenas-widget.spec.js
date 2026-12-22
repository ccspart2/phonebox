// The NAS widget: the demo serves a TrueNAS server, "NAS", with two healthy pools and a boot pool, and an Unraid server,
// "Unraid". Show picks the overview (uptime, the pools' health, CPU, memory and network) or the pools (space, layout,
// last scrub), and for Unraid also Docker; the widget never shows the address, the user or the key.
const { test, expect } = require('@playwright/test');

const config = (widgets, trueNas) => ({
  night: { enabled: false }, rules: [], shortcuts: [], display: { language: 'en' },
  pages: [{ id: 'one', title: 'One', widgets }],
  ...(trueNas ? { trueNas } : {}),
});
const big = (options = {}) => [{ id: 'tn', type: 'truenas', x: 0, y: 0, w: 6, h: 6, options }];

async function open(page, cfg) {
  await page.goto('/panel/');
  await page.evaluate((c) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify(c));
  }, cfg);
  await page.reload();
}

test('the overview shows the server, its uptime, healthy pools and the live figures', async ({ page }) => {
  await open(page, config(big()));
  const card = page.locator('.w-truenas .tn-card');
  await expect(card).toBeVisible();
  await expect(card.locator('.kp-name')).toHaveText('nas');
  await expect(card.locator('.kp-status')).toHaveText('25.04.2.6');
  // 1714065 s read 20 s ago: 19 days and 20 hours
  await expect(card.locator('.kp-info')).toHaveText('Up 19 d 20 h');
  await expect(card.locator('.tn-health')).toHaveClass(/\bok\b/);
  await expect(card.locator('.tn-health')).toHaveText('Pools healthy');
  await expect(card.locator('.tn-meter')).toHaveCount(3);
  await expect(card.locator('.tn-meter.cpu .tn-v')).toHaveText(/^\d+%$/);
  await expect(card.locator('.tn-meter.cpu .tn-s')).toHaveText(/^\d+°$/);
  // 33518276608 total, 7038345216 available: 79 % in use
  await expect(card.locator('.tn-meter.ram .tn-v')).toHaveText('79%');
  await expect(card.locator('.tn-meter.ram .tn-s')).toHaveText('ZFS cache 5.5 GB');
  await expect(card.locator('.tn-meter.net .tn-v')).toHaveText(/^↓ /);
  await expect(card.locator('.tn-meter.net .tn-s')).toHaveText(/^↑ /);
  await expect(page.locator('.w-truenas')).not.toContainText('192.168');
});

test('the pools view shows each pool with its space, layout and last scrub, then the boot pool', async ({ page }) => {
  await open(page, config(big({ show: 'pools' })));
  const pools = page.locator('.w-truenas .tn-pool');
  await expect(pools).toHaveCount(3);
  const tank = pools.nth(0);
  await expect(tank.locator('.tn-pool-name b')).toHaveText('tank');
  await expect(tank.locator('.tn-tag')).toHaveText('ONLINE');
  await expect(tank.locator('.tn-ring > b')).toHaveText('48%');
  await expect(tank.locator('.tn-l1')).toHaveText('10.1 TB of 20.9 TB');
  await expect(tank.locator('.kp-info')).toHaveText('RAIDZ1, 4 disks · Last scrub 12d ago');
  await expect(tank.locator('.st-error')).toHaveCount(0);
  await expect(pools.nth(1).locator('.kp-info')).toHaveText(/^MIRROR, 2 disks · /);
  const boot = pools.nth(2);
  await expect(boot).toHaveClass(/\bsmall\b/);
  await expect(boot.locator('.tn-pool-name b')).toHaveText('Boot pool');
  await expect(boot.locator('.tn-ring > b')).toHaveText('10%');
});

test('a 3 × 2 tile still shows the health and the meters, and the pools', async ({ page }) => {
  await open(page, config([{ id: 'tn', type: 'truenas', x: 0, y: 0, w: 3, h: 2, options: {} }]));
  const card = page.locator('.w-truenas .tn-card');
  await expect(card.locator('.tn-health')).toBeVisible();
  await expect(card.locator('.tn-meter.cpu .tn-v')).toBeVisible();
  await open(page, config([{ id: 'tn', type: 'truenas', x: 0, y: 0, w: 3, h: 2, options: { show: 'pools' } }]));
  await expect(page.locator('.w-truenas .tn-pool').first().locator('.tn-ring')).toBeVisible();
});

test('the alerts view lists the alerts, the most severe first, with their age', async ({ page }) => {
  await open(page, config(big({ show: 'alerts' })));
  const card = page.locator('.w-truenas .tn-card');
  await expect(card.locator('.kp-status')).toHaveText('2');
  const alerts = card.locator('.tn-alert');
  await expect(alerts).toHaveCount(2);
  await expect(alerts.nth(0)).toHaveClass(/\bwarn\b/);
  await expect(alerts.nth(0).locator('.tn-msg')).toHaveText('3 SSH login failures in the last 24 hours');
  await expect(alerts.nth(0).locator('.kp-info')).toHaveText(/^2\s?h\b.*ago$/);
  await expect(alerts.nth(1)).toHaveClass(/\binfo\b/);
});

test('the disks view shows each disk with its pool and temperature, warm ones marked, in the chosen unit', async ({ page }) => {
  await open(page, config(big({ show: 'disks' })));
  const disks = page.locator('.w-truenas .tn-disk');
  await expect(disks).toHaveCount(5);
  await expect(disks.nth(0).locator('.tn-pool-name')).toHaveText('sdatank');
  await expect(disks.nth(0).locator('.kp-info').first()).toHaveText('WDC WD60EFPX · 5.5 TB');
  await expect(disks.nth(0).locator('.tn-temp b')).toHaveText('36°C');
  await expect(disks.nth(0).locator('.tn-temp')).toHaveClass(/\bok\b/);
  await expect(disks.nth(0).locator('.tn-temp .kp-info')).toHaveText('Last hour 35–37°C');
  await expect(disks.nth(2).locator('.tn-temp')).toHaveClass(/\bwarn\b/); // an HDD at 47 °C
  await expect(disks.nth(3).locator('.tn-temp')).toHaveClass(/\bok\b/); // an NVMe drive at 44 °C
  await open(page, { ...config(big({ show: 'disks' })), weather: { unit: 'fahrenheit' } });
  await expect(page.locator('.w-truenas .tn-disk').nth(0).locator('.tn-temp b')).toHaveText('97°F');
  await expect(page.locator('.w-truenas')).not.toContainText('serial');
});

test('a server name that is not there, and the setting off, say so', async ({ page }) => {
  await open(page, config(big({ server: 'Backup' })));
  await expect(page.locator('.w-truenas .empty')).toHaveText('No server with this name');
  await open(page, config(big(), { enabled: false, servers: [{ name: 'NAS' }] }));
  await expect(page.locator('.w-truenas .empty')).toHaveText('Turn on NAS servers in Settings › General');
});

test('the widget is translated', async ({ page }) => {
  await open(page, { ...config(big()), display: { language: 'fr' } });
  const card = page.locator('.w-truenas .tn-card');
  await expect(card.locator('.tn-health')).toHaveText('Pools en bonne santé');
  await expect(card.locator('.tn-meter.ram .tn-k')).toHaveText('Mémoire');
});

// Unraid: three data disks and a parity disk (one of them spun down), a cache pool of two SSDs, one unread warning and
// six containers; sizes in powers of 1000, as Unraid shows them
const UNRAID = { enabled: true, servers: [{ name: 'NAS' }, { name: 'Unraid', type: 'unraid' }] };
const unraid = (show) => config(big({ server: 'Unraid', ...(show ? { show } : {}) }), UNRAID);

test('an Unraid overview shows the array and pools healthy, their space, the unread alerts and the disks', async ({ page }) => {
  await open(page, unraid());
  const card = page.locator('.w-truenas .tn-card');
  await expect(card.locator('.kp-name')).toHaveText('tower');
  await expect(card.locator('.kp-status')).toHaveText('Unraid 7.2.0');
  // 278520 s read 20 s ago: 3 days and 5 hours
  await expect(card.locator('.kp-info')).toHaveText('Up 3 d 5 h');
  await expect(card.locator('.tn-health')).toHaveClass(/\bok\b/);
  await expect(card.locator('.tn-health')).toHaveText('Array and pools healthy');
  await expect(card.locator('.tn-meter')).toHaveCount(3);
  // 14.23 TB + 312.4 GB used of 23.99 TB + 980.1 GB
  await expect(card.locator('.tn-meter.space .tn-v')).toHaveText('58%');
  await expect(card.locator('.tn-meter.space .tn-s')).toHaveText('14.5 TB of 25.0 TB');
  await expect(card.locator('.tn-meter.alerts')).toHaveClass(/\bwarn\b/);
  await expect(card.locator('.tn-meter.alerts .tn-v')).toHaveText('1');
  await expect(card.locator('.tn-meter.alerts .tn-s')).toHaveText('2 notices');
  await expect(card.locator('.tn-meter.disks .tn-v')).toHaveText('43°C');
  await expect(card.locator('.tn-meter.disks .tn-s')).toHaveText('1 of 6 spun down');
  await expect(page.locator('.w-truenas')).not.toContainText('192.168');
});

/**
 * Changes the demo's Unraid server before the widget gets it: the demo replaces fetch when it loads, so a setter keeps its
 * fetch and the panel gets one that edits /api/truenas. `kind` is what to change: a pool whose health is unknown, a pool
 * in trouble whose disks are not in the list (it stops at 40), a pool in trouble through one of its disks, an array disk
 * or a pool disk whose health is unknown, or a part that did not answer, with the reason the agent gives.
 */
async function changeUnraid(page, kind) {
  await page.addInitScript((kind) => {
    const native = window.fetch;
    let demo = null;
    const edit = (s) => {
      const pool = s.pools[0];
      if (kind === 'unknown') Object.assign(pool, { status: null, healthy: null });
      if (kind === 'poolDown') { Object.assign(pool, { status: 'DISK_DSBL', healthy: false }); s.disks = s.disks.filter((d) => d.pool !== pool.name); }
      if (kind === 'diskDown') {
        Object.assign(pool, { status: 'DISK_DSBL', healthy: false });
        Object.assign(s.disks.find((d) => d.name === 'cache2'), { status: 'DISK_DSBL', healthy: false });
      }
      // the agent's unknown health: a disk without a status, and the pool it is in
      if (kind === 'diskUnknown') Object.assign(s.disks.find((d) => d.name === 'disk2'), { status: null, healthy: null });
      if (kind === 'poolDiskUnknown') {
        Object.assign(pool, { healthy: null });
        Object.assign(s.disks.find((d) => d.name === 'cache2'), { status: null, healthy: null });
      }
      if (kind === 'notificationsOther' || kind === 'notificationsRole')
        Object.assign(s, { notices: null, alerts: null, unanswered: { notifications: kind === 'notificationsRole' ? 'role' : 'other' } });
      if (kind === 'dockerRole') Object.assign(s, { docker: null, unanswered: { docker: 'role' } });
      if (kind === 'dockerOff') s.docker = null;
    };
    const changed = async (input, init) => {
      const res = await demo(input, init);
      if (!new URL(typeof input === 'string' ? input : input.url, location.href).pathname.endsWith('/api/truenas')) return res;
      const body = await res.json();
      for (const s of body.servers || []) if (s.type === 'unraid' && s.pools?.length) edit(s);
      return new Response(JSON.stringify(body), { headers: { 'Content-Type': 'application/json' } });
    };
    Object.defineProperty(window, 'fetch', { configurable: true, get: () => (demo ? changed : native), set: (f) => { demo = f; } });
  }, kind);
}

for (const [kind, cls, text, why] of [
  ['unknown', 'unk', 'Health unknown: cache', 'a pool whose health Unraid did not give is not called healthy'],
  ['poolDown', 'err', 'Needs attention: cache', 'a pool in trouble is named when its disks are not in the list'],
  ['diskDown', 'err', 'Needs attention: cache2', 'a pool in trouble through one of its disks names the disk, not both'],
  ['diskUnknown', 'unk', 'Health unknown: disk2', 'an array disk whose health Unraid did not give is not called healthy'],
  ['poolDiskUnknown', 'unk', 'Health unknown: cache2', 'a pool unknown through one of its disks names the disk, not both'],
]) {
  test(`the Unraid overview: ${why}`, async ({ page }) => {
    await changeUnraid(page, kind);
    await open(page, unraid());
    const health = page.locator('.w-truenas .tn-card .tn-health');
    await expect(health).toHaveText(text);
    await expect(health).toHaveClass(new RegExp(`\\b${cls}\\b`));
  });
}

test('the Unraid pools view: an array disk whose health is unknown makes the array grey, not green', async ({ page }) => {
  await changeUnraid(page, 'diskUnknown');
  await open(page, unraid('pools'));
  const array = page.locator('.w-truenas .tn-card .tn-pool').first();
  await expect(array.locator('.tn-pool-name b')).toHaveText('Array');
  await expect(array.locator('.tn-tag')).toHaveClass(/\bunk\b/);
  await expect(array.locator('.tn-ring')).toHaveClass(/\bunk\b/);
});

for (const [kind, show, text, why] of [
  ['notificationsOther', 'alerts', 'The server did not answer as expected. Press Test in Settings.', 'alerts that did not answer get the general text'],
  ['notificationsRole', 'alerts', 'The key may not read this. Give it the Viewer role (see docs/TRUENAS.md).', "alerts the key's role may not read name the role"],
  ['dockerOff', 'docker', 'Docker did not answer. Check that Docker is enabled on the server.', 'Docker without an answer says so'],
  ['dockerRole', 'docker', 'The key may not read this. Give it the Viewer role (see docs/TRUENAS.md).', "Docker the key's role may not read names the role"],
]) {
  test(`the Unraid ${show} view: ${why}`, async ({ page }) => {
    await changeUnraid(page, kind);
    await open(page, unraid(show));
    await expect(page.locator('.w-truenas .tn-card .tn-note')).toHaveText(text);
  });
}

test('the Unraid pools view shows the array with its disks and last parity check, then the pool', async ({ page }) => {
  await open(page, unraid('pools'));
  const pools = page.locator('.w-truenas .tn-pool');
  await expect(pools).toHaveCount(2);
  const array = pools.nth(0);
  await expect(array.locator('.tn-pool-name b')).toHaveText('Array');
  await expect(array.locator('.tn-tag')).toHaveText('STARTED');
  await expect(array.locator('.tn-ring > b')).toHaveText('59%');
  await expect(array.locator('.tn-l1')).toHaveText('14.2 TB of 24.0 TB');
  await expect(array.locator('.kp-info')).toHaveText('Data disks: 3 · Parity: 1 · Last parity check 9d ago');
  const cache = pools.nth(1);
  await expect(cache.locator('.tn-pool-name b')).toHaveText('cache');
  await expect(cache.locator('.tn-tag')).toHaveText('OK');
  await expect(cache.locator('.tn-l1')).toHaveText('312 GB of 980 GB');
  await expect(cache.locator('.kp-info')).toHaveText('2 disks');
});

test('the Unraid alerts, disks and Docker views', async ({ page }) => {
  await open(page, unraid('alerts'));
  let card = page.locator('.w-truenas .tn-card');
  await expect(card.locator('.kp-status')).toHaveText('1');
  await expect(card.locator('.tn-alert')).toHaveCount(1);
  await expect(card.locator('.tn-alert')).toHaveClass(/\bwarn\b/);
  await expect(card.locator('.tn-alert .tn-msg')).toHaveText('Disk 2 temperature');
  await expect(card.locator('.tn-alert .kp-info')).toHaveText(/^Disk 2 reached 46 °C · 5\s?h\b.*ago$/);

  await open(page, unraid('disks'));
  const disks = page.locator('.w-truenas .tn-disk');
  await expect(disks).toHaveCount(6);
  await expect(disks.nth(0).locator('.tn-pool-name')).toHaveText('parity');
  await expect(disks.nth(0).locator('.tn-temp b')).toHaveText('34°C');
  await expect(disks.nth(0).locator('.tn-temp')).toHaveClass(/\bok\b/);
  // a spun-down disk has no temperature: Unraid does not wake it to read one
  await expect(disks.nth(3).locator('.kp-info')).toHaveText('8.00 TB · Spun down');
  await expect(disks.nth(3).locator('.tn-temp b')).toHaveText('—');
  await expect(disks.nth(3).locator('.tn-temp')).toHaveClass(/\bunk\b/);
  // a pool's other device carries its pool's name; the one that names the pool needs no tag
  await expect(disks.nth(4).locator('.tn-tag')).toHaveCount(0);
  await expect(disks.nth(5).locator('.tn-pool-name')).toHaveText('cache2cache');

  await open(page, unraid('docker'));
  card = page.locator('.w-truenas .tn-card');
  await expect(card.locator('.kp-status')).toHaveText('5/6');
  const containers = card.locator('.tn-alert');
  await expect(containers).toHaveCount(6);
  // the unhealthy one first, then those running by name, then the one stopped on purpose
  await expect(containers.locator('.tn-msg')).toHaveText(['photos', 'database', 'downloads', 'streaming', 'web', 'backup']);
  await expect(containers.nth(0)).toHaveClass(/\berr\b/);
  await expect(containers.nth(0).locator('.kp-info')).toHaveText('Running · Unhealthy');
  await expect(containers.nth(5)).toHaveClass(/\boff\b/);
  await expect(containers.nth(5).locator('.kp-info')).toHaveText('Stopped');
});

test('Docker is an Unraid view: a TrueNAS server shows its overview instead', async ({ page }) => {
  await open(page, config(big({ show: 'docker' }), UNRAID));
  const card = page.locator('.w-truenas .tn-card');
  await expect(card.locator('.kp-name')).toHaveText('nas');
  await expect(card.locator('.tn-meter.cpu')).toBeVisible();
});

test('the Unraid views are translated', async ({ page }) => {
  await open(page, { ...unraid(), display: { language: 'fr' } });
  const card = page.locator('.w-truenas .tn-card');
  await expect(card.locator('.tn-health')).toHaveText('Grappe et pools en bonne santé');
  await expect(card.locator('.tn-meter.space .tn-s')).toHaveText('14.5 To sur 25.0 To');
  await expect(card.locator('.tn-meter.disks .tn-s')).toHaveText('1 sur 6 en veille');
});
