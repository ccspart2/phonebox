const { test, expect } = require('@playwright/test');

// The All apps widget against the web demo's app list (/api/apps). The demo serves no icons, so the tests answer
// /api/apps/icon with a small picture.
async function show(page, options = {}) {
  await page.route('**/api/apps/icon**', (route) => route.fulfill({
    contentType: 'image/svg+xml',
    body: '<svg xmlns="http://www.w3.org/2000/svg" width="44" height="44"><rect width="44" height="44" fill="teal"/></svg>',
  }));
  await page.goto('/panel/style.css');
  await page.evaluate((options) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [],
      pages: [{ id: 'apps-page', title: 'Apps', widgets: [{ id: 'apps', type: 'apps', x: 0, y: 0, w: 12, h: 6, options }] }],
    }));
  }, options);
  await page.goto('/panel/');
  const widget = page.locator('[data-id="apps-page"] .w-apps');
  await expect(widget.locator('.ap-tile').first()).toBeVisible();
  return widget;
}

test('tapping an app keeps the other tiles and their icons, and marks the tapped tile busy (#2052)', async ({ page }) => {
  const widget = await show(page, { confirm: false });
  await expect.poll(() => widget.locator('img.ap-ico').count()).toBeGreaterThan(3);
  // hold the open request so the busy state can be seen
  await page.evaluate(() => {
    const real = window.fetch;
    window.__release = null;
    window.fetch = (...a) => (String(a[0]).includes('/apps/open')
      ? new Promise((resolve) => { window.__release = () => resolve(real(...a)); })
      : real(...a));
    window.__icons = [...document.querySelectorAll('[data-id="apps-page"] .ap-tile')]
      .map((tile) => [tile.title, tile, tile.querySelector('img.ap-ico')]);
  });

  const tapped = widget.locator('.ap-tile[title="Mail"]');
  await tapped.click();
  await expect(tapped).toHaveClass(/\bbusy\b/);
  await expect.poll(() => page.evaluate(() => !!window.__release)).toBe(true);
  const same = () => page.evaluate(() => window.__icons.every(([title, tile, img]) => {
    const now = document.querySelector(`[data-id="apps-page"] .ap-tile[title="${title}"]`);
    return now === tile && (!img || now.querySelector('img.ap-ico') === img);
  }));
  expect(await same()).toBe(true);

  await page.evaluate(() => window.__release());
  await expect(tapped).not.toHaveClass(/\bbusy\b/);
  expect(await same()).toBe(true);
});

test('with confirm on, the first tap arms only that tile and keeps the icons', async ({ page }) => {
  const widget = await show(page);
  await expect.poll(() => widget.locator('img.ap-ico').count()).toBeGreaterThan(3);
  await page.evaluate(() => {
    window.__imgs = [...document.querySelectorAll('[data-id="apps-page"] img.ap-ico')];
  });
  const tile = widget.locator('.ap-tile[title="Notes"]');
  await tile.click();
  await expect(tile).toHaveClass(/\barmed\b/);
  await expect(tile.locator('.ap-name')).toHaveText('Tap again to open');
  await expect(widget.locator('.ap-tile.armed')).toHaveCount(1);
  expect(await page.evaluate(() => window.__imgs.every((img) => img.isConnected))).toBe(true);
});

test('a search still narrows and restores the list with the same tiles', async ({ page }) => {
  const widget = await show(page);
  const all = await widget.locator('.ap-tile').count();
  await page.evaluate(() => { window.__music = document.querySelector('[data-id="apps-page"] .ap-tile[title="Music"]'); });
  await widget.locator('.ap-search').fill('mu');
  await expect(widget.locator('.ap-tile')).toHaveCount(1);
  await widget.locator('.ap-search').fill('');
  await expect(widget.locator('.ap-tile')).toHaveCount(all);
  expect(await page.evaluate(() => window.__music === document.querySelector('[data-id="apps-page"] .ap-tile[title="Music"]'))).toBe(true);
});
