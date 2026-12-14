const { test, expect } = require('@playwright/test');

// Settings › Phones › Disconnect (#1376): it asks first (other Wi-Fi phones must pair again), and when the rotated Wi-Fi
// key can't be read back it reloads the settings instead of taking on the new version with the old key.
async function setup(page, settingsAfter) {
  await page.goto('/settings/#s/system/phones');
  await expect(page.locator('#phoneList')).toBeVisible();
  await page.waitForFunction(() => typeof cfg === 'object' && cfg && Array.isArray(cfg.pages));
  await page.evaluate((after) => {
    window.disconnects = 0;
    window.settingsReads = 0;
    const fetchDemo = window.fetch;
    window.fetch = (input, init) => {
      const url = String(input);
      if (url.endsWith('/api/phones')) return Promise.resolve(Response.json([{ id: 'phone1', model: 'Pixel', lastSeen: Date.now() }]));
      if (url.endsWith('/api/phones/phone1/disconnect')) {
        window.disconnects++;
        return Promise.resolve(Response.json({ version: '999', blockedPhoneIds: ['phone1'], phones: [] }));
      }
      if (url.endsWith('/api/settings') && window.disconnects) {
        window.settingsReads++;
        if (after === 'fail' && window.settingsReads === 1) return Promise.resolve(new Response('{}', { status: 500 }));
      }
      return fetchDemo(input, init);
    };
  }, settingsAfter);
  await page.evaluate(() => loadPhones());
}

test('Disconnect asks first and does nothing when the question is dismissed', async ({ page }) => {
  await setup(page, 'ok');
  let message = '';
  page.once('dialog', (d) => { message = d.message(); d.dismiss(); });
  await page.locator('#phoneList button', { hasText: await page.evaluate(() => window.PhoneBoxI18n.t('s.phones.disconnect')) }).click();
  await expect.poll(() => message).toContain('pair again');
  expect(await page.evaluate(() => window.disconnects)).toBe(0);
});

test('Disconnect reloads the settings when the new Wi-Fi key cannot be read', async ({ page }) => {
  await setup(page, 'fail');
  const versionBefore = await page.evaluate(() => cfgVersion);
  page.once('dialog', (d) => d.accept());
  await page.locator('#phoneList button', { hasText: await page.evaluate(() => window.PhoneBoxI18n.t('s.phones.disconnect')) }).click();
  await expect.poll(() => page.evaluate(() => window.disconnects)).toBe(1);
  // the refresh failed, so load() read /api/settings again; the disconnect's version was not taken on
  await expect.poll(() => page.evaluate(() => window.settingsReads)).toBeGreaterThanOrEqual(2);
  expect(await page.evaluate(() => cfgVersion)).not.toBe('999');
  expect(await page.evaluate(() => cfgVersion)).toBe(versionBefore);
});

test('Revert is held off while Disconnect waits for the agent, so it cannot undo the block', async ({ page }) => {
  await setup(page, 'ok');
  await page.evaluate(() => {
    const inner = window.fetch;
    window.fetch = (input, init) => String(input).endsWith('/api/phones/phone1/disconnect')
      ? new Promise((resolve) => { window.releaseDisconnect = () => resolve(inner(input, init)); })
      : inner(input, init);
    cfg.title = 'an unsaved edit'; changed();
  });
  await expect(page.locator('#revert')).toBeEnabled();
  page.once('dialog', (d) => d.accept());
  await page.locator('#phoneList button', { hasText: await page.evaluate(() => window.PhoneBoxI18n.t('s.phones.disconnect')) }).click();
  await page.waitForFunction(() => typeof window.releaseDisconnect === 'function');
  await expect(page.locator('#revert')).toBeDisabled();
  await page.evaluate(() => { changed(); $('revert').onclick(); });
  expect(await page.evaluate(() => cfg.title)).toBe('an unsaved edit');
  await page.evaluate(() => window.releaseDisconnect());
  await expect.poll(() => page.evaluate(() => cfg.blockedPhoneIds)).toEqual(['phone1']);
  await expect(page.locator('#revert')).toBeEnabled();
});
