// The layout editor's live preview shows a key's picture the way the phone does. The settings file has no iconRev or
// iconUpload (the agent adds them for the phone, in /api/config), so the preview has to be given them, as it is given
// the wallpaper's and the page pictures' revisions; without them every key in the preview kept its emoji.
const { test, expect } = require('@playwright/test');
const PICTURE = '<svg xmlns="http://www.w3.org/2000/svg" width="50" height="50" viewBox="0 0 10 10"><rect width="10" height="10" fill="#e11d48"/></svg>';

test('the live preview shows the picture uploaded for a key, and the emoji for a key without one', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 860 });
  const asked = [];
  await page.route('**/shortcuts/icon?**', (route) => {
    const q = new URL(route.request().url()).searchParams;
    asked.push(q.get('id'));
    if (q.get('id') === 'up') return route.fulfill({ contentType: 'image/svg+xml', body: PICTURE });
    return route.fulfill({ status: 404, body: '' });
  });
  await page.goto('/settings/#pages');
  await expect(page.locator('#pageTabs .ptab')).not.toHaveCount(0);
  await page.evaluate(async () => {
    const real = window.fetch.bind(window);
    // the agent's view of the saved keys, as the phone gets it: "up" has an uploaded picture, "plain" has none
    const agent = { config: { shortcuts: [{ id: 'up', iconRev: 3, iconUpload: true }, { id: 'plain', iconUpload: false }] } };
    window.fetch = (url, options) => String(url).includes('/api/config')
      ? Promise.resolve(new Response(JSON.stringify(agent), { headers: { 'Content-Type': 'application/json' } }))
      : real(url, options);
    const cfg = await (await fetch('/api/settings')).json();
    cfg.shortcuts = [
      { id: 'up', label: 'Uploaded', icon: '🎨', color: '#6b7280', cmd: 'builtin:keys' },
      { id: 'plain', label: 'Emoji', icon: '🎬', color: '#6b7280', cmd: 'builtin:keys' },
    ];
    cfg.pages = [{ id: 'keys', title: 'Keys', widgets: [
      { id: 'b0', type: 'button', x: 0, y: 0, w: 4, h: 4, options: { id: 'up' } },
      { id: 'b1', type: 'button', x: 4, y: 0, w: 4, h: 4, options: { id: 'plain' } },
    ] }];
    document.getElementById('json').value = JSON.stringify(cfg);
    document.getElementById('applyJson').click();
  });
  await page.locator('#stageSeg button', { hasText: 'Live preview' }).click();
  const preview = page.frameLocator('#previewBox iframe');
  const keys = preview.locator('[data-id="keys"] .w-button .key');
  await expect(keys).toHaveCount(2);
  await expect(keys.nth(0).locator('.k-icon img')).toBeVisible();
  await expect(keys.nth(1).locator('.k-icon img')).toHaveCount(0);
  await expect(keys.nth(1).locator('.k-icon svg')).toBeVisible(); // the emoji, drawn as an icon
  expect(asked).not.toContain('plain'); // a key the agent says has no picture is not asked for
});

test('the live preview asks again for the key pictures after the agent failed to list them', async ({ page }) => {
  await page.clock.install();
  await page.setViewportSize({ width: 1280, height: 860 });
  await page.route('**/shortcuts/icon?**', (route) => new URL(route.request().url()).searchParams.get('id') === 'up'
    ? route.fulfill({ contentType: 'image/svg+xml', body: PICTURE }) : route.fulfill({ status: 404, body: '' }));
  await page.goto('/settings/#pages');
  await expect(page.locator('#pageTabs .ptab')).not.toHaveCount(0);
  await page.evaluate(async () => {
    const real = window.fetch.bind(window);
    window.__configCalls = 0;
    window.__agentUp = false; // the first answers fail, as a busy or restarting agent's would
    const agent = { config: { shortcuts: [{ id: 'up', iconRev: 3, iconUpload: true }] } };
    window.fetch = (url, options) => {
      if (!String(url).includes('/api/config')) return real(url, options);
      window.__configCalls++;
      return Promise.resolve(window.__agentUp
        ? new Response(JSON.stringify(agent), { headers: { 'Content-Type': 'application/json' } })
        : new Response('', { status: 503 }));
    };
    const cfg = await (await fetch('/api/settings')).json();
    cfg.shortcuts = [{ id: 'up', label: 'Uploaded', icon: '🎨', color: '#6b7280', cmd: 'builtin:keys' }];
    cfg.pages = [{ id: 'keys', title: 'Keys', widgets: [{ id: 'b0', type: 'button', x: 0, y: 0, w: 4, h: 4, options: { id: 'up' } }] }];
    document.getElementById('json').value = JSON.stringify(cfg);
    document.getElementById('applyJson').click();
  });
  const live = page.locator('#stageSeg button', { hasText: 'Live preview' });
  const layout = page.locator('#stageSeg button', { hasText: 'Layout' });
  await live.click();
  const key = page.frameLocator('#previewBox iframe').locator('[data-id="keys"] .w-button .key');
  await expect(key).toHaveCount(1);
  await expect(key.locator('.k-icon svg')).toBeVisible(); // no list: the emoji
  await expect.poll(() => page.evaluate(() => window.__configCalls)).toBeGreaterThan(0);
  // more preview updates right away do not ask a failing agent again
  const calls = await page.evaluate(() => window.__configCalls);
  await layout.click(); await live.click();
  await page.clock.runFor(1000);
  expect(await page.evaluate(() => window.__configCalls)).toBe(calls);
  // once the wait is over, the next preview update asks again, and the picture shows
  await page.evaluate(() => { window.__agentUp = true; });
  await page.clock.runFor(11000);
  await layout.click(); await live.click();
  await expect(key.locator('.k-icon img')).toBeVisible();
});
