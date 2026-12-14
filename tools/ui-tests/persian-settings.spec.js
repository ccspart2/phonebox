const { test, expect } = require('@playwright/test');

async function openSettings(page, section, language = 'fa') {
  await page.goto('/settings/');
  await page.evaluate(async (language) => {
    const response = await fetch('/api/settings');
    const cfg = await response.json();
    cfg.display = { ...cfg.display, language };
    cfg.shortcuts = [
      { id: 'calc', label: 'ماشین‌حساب', cmd: 'calc.exe', icon: '🧮' },
      { id: 'custom', label: 'میانبر سفارشی', cmd: 'C:\\Demo\\custom.exe', args: '--count 25', icon: '⭐' },
    ];
    await fetch('/api/settings', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(cfg) });
  }, language);
  await page.goto('/settings/');
  await page.evaluate((section) => { location.hash = section; }, section);
  await expect(page.locator('html')).toHaveAttribute('lang', language);
  await expect(page.locator('html')).toHaveAttribute('dir', 'rtl');
}

test('Persian settings keeps RTL labels, LTR technical inputs, and clean wrapping', async ({ page }) => {
  await page.setViewportSize({ width: 1120, height: 780 });
  await openSettings(page, 'general', 'fa');
  await expect(page.locator('#general h2')).toHaveText('عمومی');
  await expect(page.locator('#appearanceSettings output').first()).toHaveText('خودکار');

  // Technical fields stay LTR even inside the Persian RTL interface.
  for (const selector of [
    '#wifiAdbPairAddress', '#wifiAdbCode', '#wifiAdbAddress',
    '#stockSymbols', '#computerTimeIgnore', '#ignoredDeviceSerials',
    '[data-bind="photos.folder"]', '[data-bind="cameras.ffmpeg"]', '[data-bind="charge.entity"]',
  ]) {
    const el = page.locator(selector).first();
    if (await el.count()) await expect(el).toHaveCSS('direction', 'ltr');
  }

  // Long ADB paths wrap inside their card rather than overflowing horizontally.
  const fits = await page.locator('#adbFound').evaluate((hint) => {
    hint.textContent = 'C:\\platform-tools\\' + 'long-directory\\'.repeat(18) + 'adb.exe';
    return hint.scrollWidth <= hint.clientWidth &&
      document.documentElement.scrollWidth <= window.innerWidth;
  });
  expect(fits).toBe(true);

  await page.evaluate(() => { location.hash = 'pages'; });
  await expect(page.locator('#palSearch')).toHaveCSS('text-align', 'right');
  const firstRow = page.locator('#palette .pal').first();
  const icon = await firstRow.locator('.pal-ico').boundingBox();
  const text = await firstRow.locator('span:last-child').first().boundingBox();
  expect(icon.x).toBeGreaterThan(text.x);
});

test('Persian panel keeps LTR measurements, Gregorian calendar month header matching its grid, and RTL chrome', async ({ page }) => {
  await page.setViewportSize({ width: 900, height: 530 });
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, display: { language: 'fa', hour12: true, weekStart: 'auto' }, rules: [], shortcuts: [],
      weather: { city: 'تهران', unit: 'celsius' },
      pages: [{ id: 'fa-rtl', title: 'صفحه آزمایشی', widgets: [
        { id: 'clock', type: 'clock', x: 0, y: 0, w: 3, h: 2, options: { status: false, weather: false } },
        { id: 'media', type: 'media', x: 3, y: 0, w: 9, h: 2 },
        { id: 'ram', type: 'stat', x: 0, y: 2, w: 4, h: 2, options: { metric: 'ram' } },
        { id: 'gpu', type: 'gauge', x: 4, y: 2, w: 4, h: 2, options: { metric: 'gpu' } },
        { id: 'calendar', type: 'calendar', x: 8, y: 2, w: 4, h: 4 },
        { id: 'weather', type: 'weather', x: 0, y: 4, w: 5, h: 2 },
        { id: 'meters', type: 'meters', x: 5, y: 4, w: 3, h: 2 },
      ] }],
    }));
  });
  await page.clock.setFixedTime(await page.evaluate(() => new Date(2026, 0, 1, 22, 48, 59).getTime()));
  await page.goto('/panel/');
  await expect(page.locator('html')).toHaveAttribute('lang', 'fa');
  await expect(page.locator('html')).toHaveAttribute('dir', 'rtl');

  // 12-hour clock stays in left-to-right digit order inside the widget box without clipping or wrapping parts out of order.
  const bounds = await page.locator('.w-clock').evaluate((box) => {
    const outer = box.getBoundingClientRect();
    const parts = [...box.querySelectorAll('.clock span')].map((p) => p.getBoundingClientRect());
    return {
      fitsLeft: parts[0].left >= outer.left - 1,
      fitsRight: parts.at(-1).right <= outer.right + 1,
      ordered: parts.slice(1).every((p, i) => p.left >= parts[i].right - 1),
      periodText: box.querySelector('.clock .ap')?.textContent,
    };
  });
  expect(bounds.periodText).toBe('ب.ظ.');
  expect([bounds.fitsLeft, bounds.fitsRight, bounds.ordered]).toEqual([true, true, true]);

  // Calendar renders Gregorian January 2026 header in Persian to match its Gregorian 1..31 grid, and starts on Saturday (ش).
  await expect(page.locator('.w-calendar .cal-month')).toContainText('ژانویه');
  await expect(page.locator('.w-calendar .cal-h').first()).toHaveText('ش');
  const weekdays = page.locator('.w-calendar .cal-h');
  await expect(weekdays).toHaveCount(7);
  expect(await weekdays.evaluateAll((cells) => cells.every((c) => c.scrollWidth <= c.clientWidth))).toBe(true);

  // Media transport and meters stay physically LTR while text stays RTL.
  const ordered = page.locator('.m-controls [data-media], .m-controls .vol');
  const x = await ordered.evaluateAll((els) => els.map((el) => el.getBoundingClientRect().left));
  expect(x).toEqual([...x].sort((a, b) => a - b));
  for (const selector of ['.m-progress .bar', '.m-progress .times', '.w-stat .t-val', '.w-gauge .g-val', '.w-meters .track']) {
    await expect(page.locator(selector).first()).toHaveCSS('direction', 'ltr');
  }
  await expect(page.locator('.w-gauge .g-label')).toHaveText('پردازنده گرافیکی (GPU)');

  // Weather isolates signed numbers properly in RTL.
  const weather = await page.evaluate(async () => {
    const main = await import('/panel/main.js');
    main.D.weather = { current: { weather_code: 0, is_day: 1, temperature_2m: -5, apparent_temperature: -7 },
      daily: { temperature_2m_max: [2], temperature_2m_min: [-8] } };
    main.emit('weather');
    return document.querySelector('.w-weather .wx-range').textContent;
  });
  expect(weather).toContain('\u2066↑2° ↓-8°\u2069');
  expect(weather).toContain('\u2066-7°\u2069');
  await expect(page.locator('.w-weather .wx-desc')).toHaveCSS('direction', 'rtl');
});

test('Persian RTL keeps trackpad, radio carousel, and lyrics properly oriented', async ({ page }) => {
  await page.setViewportSize({ width: 900, height: 530 });
  await page.addInitScript(() => {
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, display: { language: 'fa' }, rules: [], shortcuts: [],
      pages: [{ id: 'ctrl-rtl', title: 'کنترل‌ها', widgets: [
        { id: 'tp', type: 'trackpad', x: 0, y: 0, w: 6, h: 4, options: { control: true, scrollBar: 'right' } },
        { id: 'radio', type: 'radio', x: 6, y: 0, w: 6, h: 2, options: { layout: 'carousel' } },
        { id: 'lyrics', type: 'lyrics', x: 6, y: 2, w: 6, h: 2 },
      ] }],
    }));
  });
  await page.goto('/panel/');
  await expect(page.locator('html')).toHaveAttribute('dir', 'rtl');
  const trackpad = page.locator('.deck-trackpad');
  await expect(trackpad).toHaveCSS('direction', 'ltr');
  const surface = trackpad.locator('.deck-trackpad-surface');
  const bar = trackpad.locator('.deck-trackpad-bar');
  await expect(surface).toHaveCSS('direction', 'rtl');
  const sb = await surface.boundingBox();
  const bb = await bar.boundingBox();
  expect(bb.x).toBeGreaterThanOrEqual(sb.x + sb.width - 2);
  if (await page.locator('.radio-carousel').count()) {
    await expect(page.locator('.radio-carousel').first()).toHaveCSS('direction', 'ltr');
  }
});

test('Persian locale covers all keys and follows system tag fa-IR', async ({ page }) => {
  await page.goto('/panel/');
  const result = await page.evaluate(() => {
    const I18n = window.PhoneBoxI18n;
    Object.defineProperty(navigator, 'languages', { value: ['fa-IR'], configurable: true });
    const resolved = I18n.resolveLang('auto');
    const missS = Object.keys(I18n.STRINGS.ar).filter((k) => !I18n.STRINGS.fa?.[k]);
    const missC = Object.keys(I18n.CATALOG.ar).filter((k) => !I18n.CATALOG.fa?.[k]);
    const missP = Object.keys(I18n.PANEL.ar).filter((k) => !I18n.PANEL.fa?.[k]);
    return { resolved, missS, missC, missP };
  });
  expect(result).toEqual({ resolved: 'fa', missS: [], missC: [], missP: [] });
});
