const { test, expect } = require('@playwright/test');

test('Hacker News retries after a stalled item instead of staying Loading', async ({ page }) => {
  await page.clock.install({ time: new Date('2026-12-08T12:00:00Z') });
  await page.addInitScript(() => {
    const config = JSON.stringify({ night: { enabled: false }, rules: [], shortcuts: [],
      pages: [{ id: 'news', title: 'News', widgets: [{ id: 'hn', type: 'hackernews', x: 0, y: 0, w: 12, h: 6 }] }] });
    localStorage.setItem('cfg', config);
    localStorage.setItem('pb-demo-config', config);
  });
  await page.route('https://hacker-news.firebaseio.com/v0/topstories.json', route => route.fulfill({ json: [1] }));
  let online = false, requests = 0;
  await page.route('https://hacker-news.firebaseio.com/v0/item/1.json', route => {
    requests++;
    if (online) return route.fulfill({ json: { title: 'Recovered headline', url: 'https://example.com/', score: 3 } });
    // Headers and the body never arrive for the first request.
  });
  await page.goto('/panel/');
  await expect.poll(() => requests).toBeGreaterThan(0);
  const beforeRetry = requests;
  await page.clock.runFor(11_000);
  await expect(page.locator('.w-hackernews .empty')).not.toHaveText('Loading…');
  await expect(page.locator('.w-hackernews .hn-i')).toHaveCount(0);
  online = true;
  await page.clock.runFor(61_000);
  await expect(page.locator('.w-hackernews .hn-t')).toHaveText('Recovered headline');
  expect(requests).toBeGreaterThan(beforeRetry);
});

test('Hacker News bounds a body that ignores abort without caching its late answer', async ({ page }) => {
  await page.clock.install({ time: new Date('2026-12-08T12:00:00Z') });
  await page.goto('/panel/');
  await page.evaluate(async () => {
    const { W } = await import('/panel/registry.js');
    const { store } = await import('/panel/main.js');
    store.set('nc:hn', null);
    store.set('nc:hn-ids', null);
    const original = window.fetch;
    const fixture = window.hnFixture = { started: false };
    window.fetch = (input, opts) => {
      if (String(input).endsWith('/v0/topstories.json')) return Promise.resolve(Response.json([1]));
      if (String(input).endsWith('/v0/item/1.json')) {
        fixture.signal = opts.signal;
        return Promise.resolve({ ok: true, json: () => new Promise(resolve => { fixture.started = true; fixture.release = resolve; }) });
      }
      return original(input, opts);
    };
    const box = document.createElement('div');
    box.id = 'hn-body-fixture';
    document.body.append(box);
    W.hackernews.create(box).update();
  });
  await expect.poll(() => page.evaluate(() => window.hnFixture.started)).toBe(true);
  await page.clock.runFor(11_000);
  await expect(page.locator('#hn-body-fixture .empty')).not.toHaveText('Loading…');
  expect(await page.evaluate(() => window.hnFixture.signal?.aborted)).toBe(true);
  await page.evaluate(async () => {
    window.hnFixture.release({ title: 'Late headline', score: 1 });
    await Promise.resolve();
    await Promise.resolve();
  });
  expect(await page.evaluate(async () => (await import('/panel/main.js')).store.get('nc:hn', null))).toBeNull();
});

test('Hacker News does not cache a failed batch as a fresh empty list', async ({ page }) => {
  await page.goto('/panel/');
  await page.evaluate(async () => {
    const { W } = await import('/panel/registry.js');
    const { store } = await import('/panel/main.js');
    store.set('nc:hn', null);
    store.set('nc:hn-ids', null);
    const original = window.fetch;
    window.fetch = (input, opts) => {
      if (String(input).endsWith('/v0/topstories.json')) return Promise.resolve(Response.json([1]));
      if (String(input).includes('/v0/item/1.json') || String(input).includes('/proxy?')) return Promise.reject(new TypeError('offline'));
      return original(input, opts);
    };
    const box = document.createElement('div');
    box.id = 'hn-failed-fixture';
    document.body.append(box);
    W.hackernews.create(box).update();
  });
  await expect(page.locator('#hn-failed-fixture .empty')).toHaveText('Offline');
  expect(await page.evaluate(async () => (await import('/panel/main.js')).store.get('nc:hn', null))).toBeNull();
});

for (const partial of [false, true]) {
  test(`Hacker News HTTP failure ${partial ? 'keeps only successful stories' : 'does not cache a blank story'}`, async ({ page }) => {
    await page.goto('/panel/');
    await page.evaluate(async partial => {
      const { W } = await import('/panel/registry.js');
      const { store } = await import('/panel/main.js');
      store.set('nc:hn', null);
      store.set('nc:hn-ids', null);
      const original = window.fetch;
      window.fetch = (input, opts) => {
        if (String(input).endsWith('/v0/topstories.json')) return Promise.resolve(Response.json(partial ? [1, 2] : [1]));
        if (String(input).endsWith('/v0/item/1.json')) return Promise.resolve(Response.json({ error: 'Service unavailable' }, { status: 503 }));
        if (String(input).endsWith('/v0/item/2.json')) return Promise.resolve(Response.json({ title: 'Healthy story', score: 5 }));
        return original(input, opts);
      };
      const box = document.createElement('div');
      box.id = 'hn-http-fixture';
      document.body.append(box);
      W.hackernews.create(box).update();
    }, partial);
    if (partial) {
      await expect(page.locator('#hn-http-fixture .hn-t')).toHaveText('Healthy story');
      expect(await page.evaluate(async () => (await import('/panel/main.js')).store.get('nc:hn').data.length)).toBe(1);
    } else {
      await expect(page.locator('#hn-http-fixture .empty')).toHaveText('Offline');
      expect(await page.evaluate(async () => (await import('/panel/main.js')).store.get('nc:hn', null))).toBeNull();
    }
  });
}
