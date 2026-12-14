// A sideways swipe inside a Custom HTML widget's frame never reaches the pager; with the widget's "A sideways swipe turns
// the page" on, the frame tells the panel, which turns the page (and wraps at either end) like a swipe on the pager. A
// part that keeps sideways moves for itself does not, and without the option nothing changes (#1418).
const { test, expect } = require('@playwright/test');

test.use({ hasTouch: true });

test.beforeEach(async ({ page }) => {
  await page.addInitScript(() => {
    // overscroll-behavior keeps the frame's own scroll from chaining to the pager, so only the panel's answer to the
    // frame's message can turn the page
    const html = '<style>html,body{overscroll-behavior:none}</style><div style="height:40%">free</div><div style="height:30%;touch-action:pan-y">own swipes</div>'
      + '<input type="range" style="width:100%;height:30%;margin:0">';
    const config = JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [],
      pages: [
        { id: 'one', title: 'One', widgets: [{ id: 'h1', type: 'html', x: 0, y: 0, w: 12, h: 6, options: { html, swipe: true } }] },
        { id: 'two', title: 'Two', widgets: [{ id: 'h2', type: 'html', x: 0, y: 0, w: 12, h: 6, options: { html, swipe: true } }] },
        { id: 'three', title: 'Three', widgets: [{ id: 'h3', type: 'html', x: 0, y: 0, w: 12, h: 6, options: { html } }] },
      ],
    });
    localStorage.setItem('cfg', config);
    localStorage.setItem('pb-demo-config', config);
  });
  await page.goto('/panel/');
  const frame = await (await page.locator('[data-id="one"] iframe.html-frame').elementHandle()).contentFrame();
  await expect.poll(() => frame.evaluate(() => typeof window.phonebox?.goto)).toBe('function');
  await page.evaluate(() => window.onAppPause(true));
});

const curPage = (page) => page.evaluate(async () => (await import('/panel/main.js')).curPage);

/** The page once the pager has stopped moving: its scroll position unchanged for 300 ms and on a page boundary. */
async function settledPage(page) {
  await expect.poll(() => page.evaluate(() => new Promise((done) => {
    const pager = document.getElementById('pager');
    const at = pager.scrollLeft;
    setTimeout(() => done(pager.scrollLeft === at && Math.abs(at / pager.clientWidth - Math.round(at / pager.clientWidth)) < 0.01), 300);
  })), { timeout: 5000 }).toBe(true);
  return curPage(page);
}

async function swipe(page, id, fy, dx) {
  const b = await page.locator(`[data-id="${id}"] iframe.html-frame`).boundingBox();
  const from = { x: b.x + b.width / 2, y: b.y + b.height * fy };
  const cdp = await page.context().newCDPSession(page);
  const pt = (x) => [{ x: Math.round(x), y: Math.round(from.y), id: 1 }];
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: pt(from.x) });
  for (let i = 1; i <= 6; i++) {
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: pt(from.x + dx * i / 6) });
    await page.waitForTimeout(16);
  }
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  await cdp.detach();
}

test('a swipe inside the frame turns the page both ways', async ({ page }) => {
  await swipe(page, 'one', 0.2, -200);
  await expect.poll(() => curPage(page)).toBe(1);
  await swipe(page, 'two', 0.2, 200);
  await expect.poll(() => curPage(page)).toBe(0);
});

test('a swipe right inside the frame on the first page wraps to the last page', async ({ page }) => {
  await swipe(page, 'one', 0.2, 200);
  await expect.poll(() => curPage(page)).toBe(2);
});

const frameOf = async (page, id) => (await page.locator(`[data-id="${id}"] iframe.html-frame`).elementHandle()).contentFrame();

test('a swipe on a part that keeps sideways moves, a slider or a short move does not turn the page', async ({ page }) => {
  await swipe(page, 'one', 0.55, -200);
  expect(await settledPage(page)).toBe(0);
  await swipe(page, 'one', 0.85, -200);
  expect(await settledPage(page)).toBe(0);
  // a few pixels is a tap, not a swipe
  await swipe(page, 'one', 0.2, -20);
  expect(await settledPage(page)).toBe(0);
});

// (a touchend is not cancelable once the swipe has started to move the pager, so it is not tried here)
for (const type of ['touchstart', 'touchmove']) {
  test(`a swipe whose ${type} the page cancels in a window listener of its own does not turn the page`, async ({ page }) => {
    // added after the prelude's own listeners, so it runs after them
    await (await frameOf(page, 'one')).evaluate((t) => addEventListener(t, (e) => e.preventDefault(), { passive: false }), type);
    await swipe(page, 'one', 0.2, -200);
    expect(await settledPage(page)).toBe(0);
  });
}

// the prelude watches in the capture phase: a listener below the window that also stops the event is still seen
for (const type of ['touchstart', 'touchmove']) {
  test(`a swipe whose ${type} the page cancels and stops below the window does not turn the page`, async ({ page }) => {
    await (await frameOf(page, 'one')).evaluate((t) => document.body.addEventListener(t, (e) => { e.preventDefault(); e.stopPropagation(); }, { passive: false }), type);
    await swipe(page, 'one', 0.2, -200);
    expect(await settledPage(page)).toBe(0);
  });
}

test('without the option a swipe inside the frame leaves the page as it is', async ({ page }) => {
  await page.evaluate(async () => (await import('/panel/main.js')).goPage(2, true));
  await expect.poll(() => curPage(page)).toBe(2);
  const frame = await frameOf(page, 'three');
  await expect.poll(() => frame.evaluate(() => typeof window.phonebox?.goto)).toBe('function');
  await swipe(page, 'three', 0.2, -200);
  expect(await settledPage(page)).toBe(2);
  await swipe(page, 'three', 0.2, 200);
  expect(await settledPage(page)).toBe(2);
});
