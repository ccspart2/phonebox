const { test, expect } = require('@playwright/test');

const bg = (page) => page.evaluate(() => getComputedStyle(document.body).backgroundColor);
const LIGHT = 'rgb(244, 245, 247)';
const DARK = 'rgb(12, 14, 18)';

async function open(page, scheme, saved) {
  await page.emulateMedia({ colorScheme: scheme });
  await page.goto('/settings/');
  await page.evaluate((saved) => { if (saved) localStorage.setItem('pb-color-scheme', saved); else localStorage.removeItem('pb-color-scheme'); }, saved);
  await page.reload();
  await page.waitForFunction(() => typeof cfg === 'object' && cfg);
}

test('the settings page follows the system color scheme until one is chosen', async ({ page }) => {
  await open(page, 'dark', null);
  expect(await bg(page)).toBe(DARK);
  await expect(page.locator('#themeSel')).toHaveValue('auto');
  await open(page, 'light', null);
  expect(await bg(page)).toBe(LIGHT);
});

test('choosing Light or Dark overrides the system and is remembered', async ({ page }) => {
  await open(page, 'dark', null);
  await page.locator('#themeSel').selectOption('light');
  expect(await bg(page)).toBe(LIGHT);
  await page.reload();
  await expect(page.locator('#themeSel')).toHaveValue('light');
  expect(await bg(page)).toBe(LIGHT);

  await open(page, 'light', null);
  await page.locator('#themeSel').selectOption('dark');
  expect(await bg(page)).toBe(DARK);
  await page.reload();
  expect(await bg(page)).toBe(DARK);
});

test('Follow system clears the choice', async ({ page }) => {
  await open(page, 'dark', 'light');
  expect(await bg(page)).toBe(LIGHT);
  await page.locator('#themeSel').selectOption('auto');
  expect(await bg(page)).toBe(DARK);
  expect(await page.evaluate(() => localStorage.getItem('pb-color-scheme'))).toBeNull();
});

// The phone panel: the Theme "Follow system" choice picks White in light mode and the default dark theme otherwise.
for (const [scheme, theme] of [['light', 'white'], ['dark', 'default']]) {
  test(`the panel's Follow system theme is ${theme} when the system is ${scheme}`, async ({ page }) => {
    await page.emulateMedia({ colorScheme: scheme });
    await page.goto('/panel/style.css');
    await page.evaluate(() => {
      localStorage.clear();
      localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [], display: { idleReturnSec: 0, theme: 'system' },
        pages: [{ id: 'p', title: 'P', widgets: [{ id: 'note', type: 'note', x: 0, y: 0, w: 6, h: 6, options: { text: 'Hi' } }] }] }));
    });
    await page.goto('/panel/');
    await expect(page.locator('.w-note').first()).toBeVisible();
    await expect(page.locator('body')).toHaveAttribute('data-theme', theme);
    // and it follows the system while the panel is open
    await page.emulateMedia({ colorScheme: scheme === 'light' ? 'dark' : 'light' });
    await expect(page.locator('body')).toHaveAttribute('data-theme', scheme === 'light' ? 'default' : 'white');
  });
}

// The Android app: its WebView's prefers-color-scheme follows the app's dark theme, so the phone's setting comes from
// the bridge (MainActivity.Bridge.systemTheme) and window.onAndroidTheme announces a change.
async function openPanel(page, { theme, media = 'dark', native, widgets }) {
  await page.emulateMedia({ colorScheme: media });
  if (native) {
    await page.addInitScript((native) => {
      window.__native = native;
      window.Android = { systemTheme: () => window.__native, haptic() {} };
    }, native);
  }
  await page.goto('/panel/style.css');
  await page.evaluate((config) => { localStorage.clear(); localStorage.setItem('pb-demo-config', JSON.stringify(config)); }, {
    night: { enabled: false }, shortcuts: [], display: { idleReturnSec: 0, theme },
    pages: [{ id: 'p', title: 'P', widgets: widgets || [{ id: 'note', type: 'note', x: 0, y: 0, w: 6, h: 6, options: { text: 'Hi' } }] }],
  });
  await page.goto('/panel/');
  await expect(page.locator('#pager .w').first()).toBeVisible();
}
const setPhone = (page, value) => page.evaluate((value) => { window.__native = value; window.onAndroidTheme(); }, value);

for (const [native, media, first, second] of [['light', 'dark', 'white', 'default'], ['dark', 'light', 'default', 'white']]) {
  test(`in the Android app the phone's ${native} setting wins over a ${media} media query`, async ({ page }) => {
    await openPanel(page, { theme: 'system', media, native });
    await expect(page.locator('body')).toHaveAttribute('data-theme', first);
    await setPhone(page, native === 'light' ? 'dark' : 'light');
    await expect(page.locator('body')).toHaveAttribute('data-theme', second);
  });
}

for (const theme of ['default', 'amoled', 'white', 'neumorphism', 'depth']) {
  test(`the explicit ${theme} theme ignores the phone's setting`, async ({ page }) => {
    await openPanel(page, { theme, media: 'light', native: 'light' });
    await expect(page.locator('body')).toHaveAttribute('data-theme', theme);
    await setPhone(page, 'dark');
    await page.emulateMedia({ colorScheme: 'dark' });
    await expect(page.locator('body')).toHaveAttribute('data-theme', theme);
  });
}

test('a system theme change repaints the widgets in place', async ({ page }) => {
  const at = (id, type, x, y, options = {}) => ({ id, type, x, y, w: 3, h: 3, options });
  await openPanel(page, {
    theme: 'system', native: 'dark',
    widgets: [
      at('mem', 'meters', 0, 0), at('ram', 'stat', 3, 0, { metric: 'ram' }), at('gauge', 'gauge', 6, 0, { metric: 'ram' }),
      at('chart', 'chart', 9, 0, { metrics: ['ram'] }), at('gpu', 'gpu', 0, 3), at('ring', 'quotaring', 3, 3, { provider: 'claude' }),
      at('quotas', 'quotas', 6, 3), at('stack', 'stack', 9, 3, { widgets: [{ type: 'gauge', options: { metric: 'ram' } }], interval: 0 }),
    ],
  });
  await expect(page.locator('.w-meters .meter').first()).toBeVisible();
  await expect(page.locator('.w-quotas .q-card').first()).toBeVisible();
  const colors = () => page.evaluate(() => {
    const of = (selector, name) => document.querySelector(selector).style.getPropertyValue(name).trim();
    return {
      meters: of('#pager .w-meters', '--c'), stat: of('#pager .w-stat', '--c'), gauge: of('#pager > * .w-gauge:not(.stack-item *)', '--q'),
      chart: of('#pager .w-chart', '--c'), gpu: of('#pager .w-gpu', '--c'), ring: of('#pager .w-quotaring', '--q'),
      quotas: of('#pager .w-quotas .q-card', '--q'), stacked: of('#pager .stack-item .w-gauge', '--q'),
    };
  });
  const dark = await colors();
  expect(dark).toMatchObject({ meters: '#a78bfa', stat: '#a78bfa', gauge: '#a78bfa', chart: '#a78bfa', gpu: '#84cc16', stacked: '#a78bfa' });
  await page.evaluate(() => { window.__widgets = [...document.querySelectorAll('#pager .w')]; });

  await setPhone(page, 'light');
  await expect(page.locator('body')).toHaveAttribute('data-theme', 'white');
  const light = await colors();
  expect(light).toMatchObject({ meters: '#6740a2', stat: '#6740a2', gauge: '#6740a2', chart: '#6740a2', gpu: '#4a6810', stacked: '#6740a2' });
  expect(light.ring).not.toBe(dark.ring);
  expect(light.quotas).not.toBe(dark.quotas);
  // the same elements: nothing was rebuilt, not even by the next layout pass (a settings reload runs one)
  await page.evaluate(async () => (await import('./main.js')).buildLayout());
  expect(await page.evaluate(() => window.__widgets.every((box) => box.isConnected))).toBe(true);

  await setPhone(page, 'dark');
  expect(await colors()).toEqual(dark);
});

test('Follow system is saved as the panel theme', async ({ page }) => {
  await page.goto('/settings/#general');
  const theme = page.locator('[data-bind="display.theme"]');
  await expect(theme).toBeVisible();
  await theme.selectOption('system');
  await expect(page.locator('#save')).toBeEnabled();
  const sent = await page.evaluate(async () => {
    const original = window.fetch;
    let body = null;
    window.fetch = (url, options) => {
      if (String(url) === '/api/settings' && options?.method === 'PUT') body = JSON.parse(options.body);
      return original(url, options);
    };
    try { await document.getElementById('save').onclick(); } finally { window.fetch = original; }
    return body;
  });
  expect(sent.display.theme).toBe('system');
});
