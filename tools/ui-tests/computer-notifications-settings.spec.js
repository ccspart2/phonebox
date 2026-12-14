// The Computer system notifications card in Settings: Linux only, off by default, sub-controls disabled
// when the main switch is off.
const { test, expect } = require('@playwright/test');

const config = (computerNotifications) => ({
  display: { language: 'en', theme: 'default' },
  pages: [],
  computerNotifications: { enabled: false, apps: [], titleOnly: false, ...computerNotifications },
});

async function open(page, cfg, os) {
  await page.goto('/panel/style.css');
  await page.evaluate((c) => localStorage.setItem('pb-demo-config', JSON.stringify(c)), cfg);
  await page.goto('/settings/#general');
  await page.evaluate(async (osName) => {
    const real = window.fetch;
    window.__saveCalls = [];
    window.fetch = async (input, init) => {
      const url = String(input);
      if (url.endsWith('/api/settings') && (init?.method === 'POST' || init?.method === 'PUT')) {
        window.__saveCalls.push(JSON.parse(init.body));
        return new Response(JSON.stringify({ ok: true }), { headers: { 'Content-Type': 'application/json' } });
      }
      const r = await real(input, init);
      if (url.endsWith('/api/info')) {
        const d = await r.json();
        d.os = osName;
        return new Response(JSON.stringify(d), { headers: { 'Content-Type': 'application/json' } });
      }
      return r;
    };
    await loadInfo();
  }, os);
}

test('the card is shown on Linux and hidden elsewhere', async ({ page }) => {
  await open(page, config({}), 'windows');
  await expect(page.locator('#computerNotificationsCard')).toBeHidden();
  await open(page, config({}), 'macos');
  await expect(page.locator('#computerNotificationsCard')).toBeHidden();
  await open(page, config({}), 'linux');
  await expect(page.locator('#computerNotificationsCard')).toBeVisible();
  // there is no switch for all apps: only the allow-list, which starts empty
  await expect(page.locator('#computerNotificationsCard input[type="checkbox"]')).toHaveCount(2);
  // Check defaults
  await expect(page.locator('[data-bind="computerNotifications.enabled"]')).not.toBeChecked();
  await expect(page.locator('[data-bind="computerNotifications.titleOnly"]')).not.toBeChecked();
  await expect(page.locator('#computerNotificationsApps')).toHaveValue('');
});

test('sub-controls are disabled when the main switch is off', async ({ page }) => {
  await open(page, config({}), 'linux');
  await expect(page.locator('#computerNotificationsApps')).toBeDisabled();
  await expect(page.locator('#computerNotificationsTitleOnly')).toBeDisabled();

  // Turn on the main switch
  await page.locator('label.switch', { has: page.locator('[data-bind="computerNotifications.enabled"]') }).click();
  await expect(page.locator('[data-bind="computerNotifications.enabled"]')).toBeChecked();
  await expect(page.locator('#computerNotificationsApps')).toBeEnabled();
  await expect(page.locator('#computerNotificationsTitleOnly')).toBeEnabled();

  // Turn it back off
  await page.locator('label.switch', { has: page.locator('[data-bind="computerNotifications.enabled"]') }).click();
  await expect(page.locator('#computerNotificationsApps')).toBeDisabled();
  await expect(page.locator('#computerNotificationsTitleOnly')).toBeDisabled();
});

test('saved settings come back on', async ({ page }) => {
  await open(page, config({ enabled: true, apps: ['Firefox', 'Thunderbird'], titleOnly: true }), 'linux');
  await expect(page.locator('[data-bind="computerNotifications.enabled"]')).toBeChecked();
  await expect(page.locator('[data-bind="computerNotifications.titleOnly"]')).toBeChecked();
  await expect(page.locator('#computerNotificationsApps')).toHaveValue('Firefox\nThunderbird');
  await expect(page.locator('#computerNotificationsApps')).toBeEnabled();
  await expect(page.locator('#computerNotificationsTitleOnly')).toBeEnabled();
});

test('saving posts the computerNotifications section', async ({ page }) => {
  await open(page, config({}), 'linux');
  await page.locator('label.switch', { has: page.locator('[data-bind="computerNotifications.enabled"]') }).click();
  await page.locator('#computerNotificationsApps').fill('Chrome\nFirefox');
  await page.locator('#computerNotificationsTitleOnly').check();

  await page.locator('#save').click();
  await expect.poll(() => page.evaluate(() => window.__saveCalls)).toHaveLength(1);

  const saved = await page.evaluate(() => window.__saveCalls[0]);
  expect(saved.computerNotifications).toEqual({
    enabled: true,
    apps: ['Chrome', 'Firefox'],
    titleOnly: true,
  });
});
