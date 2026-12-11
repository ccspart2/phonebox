// A card whose content loses its layout when a tap re-renders it (seen on Chromium 119 in an Android 7 tablet's
// WebView: everything inside the card measures 0 x 0 and nothing is drawn) gets a fresh layout; other cards, and cards
// that are laid out normally, are left alone.
const { test, expect } = require('@playwright/test');

async function show(page, widgets) {
  await page.goto('/panel/style.css');
  await page.evaluate((widgets) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [], display: { idleReturnSec: 0 },
      pages: [{ id: 'one', title: 'One', widgets }],
    }));
  }, widgets);
  await page.goto('/panel/');
}

const notes = [
  { id: 'n1', type: 'note', x: 0, y: 0, w: 6, h: 4, options: { text: 'Tapped' } },
  { id: 'n2', type: 'note', x: 6, y: 0, w: 6, h: 4, options: { text: 'Other' } },
];

// What the WebView bug leaves behind, reproduced with CSS: a tap on the first card re-renders it and leaves every child
// measuring 0 x 0. The fix hides the card for one synchronous layout and shows it again; both changes land in one
// observer callback, so record the style each change replaced.
async function collapseOnTap(page, inline) {
  await expect(page.locator('.w-note')).toHaveCount(2);
  await page.addStyleTag({
    content: '.w-note.collapse-test > * { display: block !important; width: 0 !important; height: 0 !important; '
      + 'min-width: 0 !important; min-height: 0 !important; padding: 0 !important; margin: 0 !important; '
      + 'border: 0 !important; overflow: hidden !important; flex: none !important }',
  });
  await page.evaluate((inline) => {
    const [tapped, other] = document.querySelectorAll('.w-note');
    if (inline) tapped.style.display = inline;
    tapped.addEventListener('click', () => {
      tapped.classList.add('collapse-test');
      tapped.append(document.createElement('span'));
    });
    window.__seen = { tapped: [], other: [] };
    const watch = (el, list) => new MutationObserver((changes) => changes.forEach((c) => list.push(c.oldValue)))
      .observe(el, { attributes: true, attributeFilter: ['style'], attributeOldValue: true });
    watch(tapped, window.__seen.tapped);
    watch(other, window.__seen.other);
  }, inline);
}

test('a card whose content collapses after a tap gets a fresh layout', async ({ page }) => {
  await show(page, notes);
  await collapseOnTap(page);
  await page.locator('.w-note').first().click();
  await expect.poll(() => page.evaluate(() => window.__seen.tapped.some((s) => /display: none/.test(s)))).toBe(true);
  expect(await page.evaluate(() => document.querySelector('.w-note').style.display)).toBe('');
  expect(await page.evaluate(() => window.__seen.other)).toEqual([]);
});

test('the card keeps its own inline display after the fresh layout', async ({ page }) => {
  await show(page, notes);
  await collapseOnTap(page, 'flex');
  await page.locator('.w-note').first().click();
  await expect.poll(() => page.evaluate(() => window.__seen.tapped.some((s) => /display: none/.test(s)))).toBe(true);
  await expect(page.locator('.w-note').first()).toHaveCSS('display', 'flex');
});

// A square counter lays its content out through a display: contents wrapper, which measures 0 x 0 by design.
test('a card laid out normally is left alone when a tap changes it', async ({ page }) => {
  await show(page, [{ id: 'c1', type: 'counter', x: 0, y: 0, w: 4, h: 4, options: {} }]);
  const card = page.locator('.w-counter');
  await expect(card).toBeVisible();
  await expect(card.locator('.timer-layout')).toHaveCSS('display', 'contents');
  await page.evaluate(() => {
    window.__seen = [];
    const card = document.querySelector('.w-counter');
    new MutationObserver((changes) => changes.forEach((c) => window.__seen.push(c.oldValue)))
      .observe(card, { attributes: true, attributeFilter: ['style'], attributeOldValue: true });
  });
  await card.locator('.pb.main').click();
  await expect(card.locator('.ct-n')).toHaveText('1');
  await card.locator('.pb.main').click();
  await expect(card.locator('.ct-n')).toHaveText('2');
  // the check runs on the next animation frame after the change: let two frames pass before reading
  await page.evaluate(() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(done))));
  expect(await page.evaluate(() => window.__seen)).toEqual([]);
});
