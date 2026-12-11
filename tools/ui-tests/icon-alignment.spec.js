const { test, expect } = require('@playwright/test');

const config = {
  display: { language: 'en' }, rules: [],
  shortcuts: [
    { id: 'lock', label: 'Lock', icon: '🔒', cmd: 'builtin:lock' },
    { id: 'files', label: 'Files', icon: '📁', cmd: 'builtin:keys' },
    { id: 'snip', label: 'Snip', icon: '✂️', cmd: 'builtin:keys' },
    { id: 'volume', label: 'Volume', icon: '🔉', cmd: 'builtin:keys' },
  ],
  pages: [{ id: 'icons', title: 'Icons', enabled: true, widgets: [
    { id: 'clock', type: 'clock', x: 0, y: 0, w: 6, h: 3 },
    { id: 'music', type: 'media', x: 6, y: 0, w: 6, h: 3 },
    { id: 'keys', type: 'shortcuts', x: 0, y: 3, w: 12, h: 3, options: { columns: 4 } },
  ] }],
};

test.beforeEach(async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.addInitScript((config) => localStorage.setItem('pb-demo-config', JSON.stringify(config)), config);
});

async function expectCentered(icons, container) {
  const deltas = await icons.evaluateAll((svgs, selector) => svgs.map((svg) => {
    const frame = svg.getBoundingClientRect(), bounds = svg.getBBox(), view = svg.viewBox.baseVal;
    const parent = svg.closest(selector).getBoundingClientRect();
    const drawingX = frame.left + (bounds.x + bounds.width / 2 - view.x) * frame.width / view.width;
    const drawingY = frame.top + (bounds.y + bounds.height / 2 - view.y) * frame.height / view.height;
    return {
      icon: svg.dataset.icon,
      x: drawingX - (parent.left + parent.width / 2),
      artworkY: drawingY - (frame.top + frame.height / 2),
    };
  }), container);
  expect(deltas.length).toBeGreaterThan(0);
  for (const { icon, x, artworkY } of deltas) {
    expect(Math.abs(x), icon + ' horizontal alignment').toBeLessThan(0.5);
    expect(Math.abs(artworkY), icon + ' SVG frame alignment').toBeLessThan(0.5);
  }
}

test('widget icons are centered in the layout editor, palette and template previews', async ({ page }) => {
  await page.goto('/settings/#pages');
  const tiles = page.locator('#canvas .wb-ico > svg');
  await expect(tiles).toHaveCount(3);
  await expectCentered(tiles, '.wb');

  await page.locator('#palSearch').fill('clock');
  const palette = page.locator('#palette .pal-ico > svg[data-icon="clock"]');
  await expect(palette).toHaveCount(1);
  await expectCentered(palette, '.pal-ico');

  await page.getByRole('button', { name: /New page$/ }).click();
  const clock = page.locator('#modalBody .mini > span > svg[data-icon="clock"]').first();
  await expect(clock).toBeVisible();
  await expectCentered(clock, '.mini > span');
});

test('the same stock shortcuts are centered in Settings and on the phone panel', async ({ page }) => {
  await page.goto('/settings/#shortcuts');
  const previews = page.locator('#deck .key:not(.add) .ki > svg');
  await expect(previews).toHaveCount(4);
  await expectCentered(previews, '.key');

  await page.goto('/panel/');
  const buttons = page.locator('#pager .key .k-icon > svg');
  await expect(buttons).toHaveCount(4);
  await expectCentered(buttons, '.key');
});

test('icons before text keep the inline gap, and trailing icons have no extra gap', async ({ page }) => {
  for (const path of ['/settings/#pages', '/panel/']) {
    await page.goto(path);
    const margins = await page.evaluate(async (settings) => {
      const render = settings ? window.eval('rich') : (await import('/panel/main.js')).rich;
      return ['🔒 Lock', 'Lock 🔒', '🔒'].map((text) => render(text).querySelector('svg').classList.contains('m'));
    }, path.startsWith('/settings'));
    expect(margins).toEqual([true, false, false]);
  }
});
