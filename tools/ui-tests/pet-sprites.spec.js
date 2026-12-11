const { test, expect } = require('@playwright/test');

// The Pet widget as a character from PNG frames (the "sprites" option): the agent lists a folder's frames at
// /api/pets/<name>; the widget fetches the frames of the animation it needs and draws them on a canvas.
const QUIET = { reactAi: false, reactPc: false, reactCi: false, reactMusic: false, reactQuota: false };
// a 2x2 PNG, enough to decode
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFUlEQVR4nGP8z8Dwn4GBgYEJRIAwAB8XAgICR7MUAAAAAElFTkSuQmCC', 'base64');
const MANIFEST = { w: 2, h: 2, fps: 6, anchor: 'bottom', v: 'abc123',
  anims: { idle: { n: 2, fps: 4 }, love: { n: 1, fps: 4 }, 'wake-up': { n: 2, fps: 6 } }, transitions: { 'sleeping>*': 'wake-up' } };

async function layout(page, options, routes = {}) {
  const asked = [];
  await page.route('**/api/pets/**', (route) => {
    const url = new URL(route.request().url());
    asked.push(url.pathname.replace(/^.*\/api/, '') + url.search);
    if (url.pathname.endsWith('/pets/cat')) return route.fulfill({ json: routes.manifest || MANIFEST });
    if (/\/pets\/cat\/[a-z-]+_\d+\.png$/.test(url.pathname)) return route.fulfill({ body: PNG, contentType: 'image/png' });
    return route.fulfill({ status: 404, body: '' });
  });
  await page.goto('/panel/');
  await page.evaluate((options) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [], pages: [
      { id: 'p', title: 'P', enabled: true, widgets: [{ id: 'a', type: 'pet', x: 0, y: 0, w: 6, h: 6, options }] }] }));
  }, options);
  await page.reload();
  return asked;
}

test('draws the character from its frames instead of the slime', async ({ page }) => {
  const errors = [];
  page.on('pageerror', (e) => errors.push(String(e)));
  const asked = await layout(page, { ...QUIET, sprites: 'cat' });
  const w = page.locator('.w-pet');
  await expect(w.locator('canvas.pet-canvas')).toHaveCount(1);
  await expect(w.locator('svg')).toHaveCount(0);
  await expect(w).toHaveAttribute('data-anim', 'idle');
  await expect(w).toHaveAttribute('data-reason', 'free');
  // the frames of the animation on screen and of the transitions, each with the folder's stamp
  expect(asked).toContain('/pets/cat');
  expect(asked).toContain('/pets/cat/idle_0.png?v=abc123');
  expect(asked).toContain('/pets/cat/idle_1.png?v=abc123');
  expect(asked).toContain('/pets/cat/wake-up_1.png?v=abc123');
  expect(errors).toEqual([]);
});

test('a tap shows its love animation and a heart', async ({ page }) => {
  await layout(page, { ...QUIET, sprites: 'cat' });
  const w = page.locator('.w-pet');
  await expect(w).toHaveAttribute('data-anim', 'idle');
  await w.locator('canvas').click();
  await expect(w).toHaveAttribute('data-reason', 'touch');
  await expect(w).toHaveAttribute('data-anim', 'love');
  await expect(w.locator('.pet-caption')).toHaveText('♥');
});

test('without the caption option it draws no text', async ({ page }) => {
  await layout(page, { ...QUIET, sprites: 'cat', caption: false });
  const w = page.locator('.w-pet');
  await expect(w).toHaveAttribute('data-anim', 'idle');   // loaded: the tap's moment does not pass while it loads
  await w.locator('canvas').click();
  await expect(w).toHaveAttribute('data-anim', 'love');
  await expect(w.locator('.pet-caption')).toHaveText('');
});

test('a folder that is not there says so instead of breaking the page', async ({ page }) => {
  const errors = [];
  page.on('pageerror', (e) => errors.push(String(e)));
  await layout(page, { ...QUIET, sprites: 'dog' });
  await expect(page.locator('.w-pet .pet-caption')).toHaveText('Character not found: dog');
  expect(errors).toEqual([]);
});
