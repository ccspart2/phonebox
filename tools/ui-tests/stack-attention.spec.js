// A Smart Stack card can ask to be shown while it has something to say (#1491): a Custom HTML card calls
// phonebox.attention(true | false), and a card marked attentionOnly stays out of the rotation, the swipes and the dots
// until it asks.
const { test, expect } = require('@playwright/test');

const html = (id, extra = {}) => ({ id, type: 'html', options: { html: `<p>${id}</p>` }, ...extra });

async function layout(page, cards, stack = {}) {
  await page.goto('/panel/style.css');
  await page.evaluate(({ cards, stack }) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [], pages: [{ id: 'test', title: 'Test', enabled: true,
      widgets: [{ id: 's', type: 'stack', x: 0, y: 0, w: 6, h: 4, options: { interval: 0, ...stack, widgets: cards } }] }] }));
  }, { cards, stack });
  await page.goto('/panel/');
  await expect(page.locator('.w-stack')).toBeVisible();
}

// the window.phonebox of a Custom HTML card, once its frame has loaded
async function card(page, id) {
  const handle = await page.locator(`.stack-item:has(.w-html) iframe.html-frame >> nth=${id}`).elementHandle();
  const frame = await handle.contentFrame();
  await expect.poll(() => frame.evaluate(() => typeof window.phonebox?.attention)).toBe('function');
  return frame;
}

const active = (page) => page.locator('.stack-item.active');

test('a card that asks is shown, and the card shown before comes back when it lets go', async ({ page }) => {
  await layout(page, [{ id: 'cpu', type: 'stat', options: { metric: 'cpu' } }, html('alert')]);
  await expect(active(page).locator('.w-stat')).toHaveCount(1);
  const alert = await card(page, 0);
  await alert.evaluate(() => phonebox.attention(true));
  await expect(active(page).locator('.w-html')).toHaveCount(1);
  await alert.evaluate(() => phonebox.attention(false));
  await expect(active(page).locator('.w-stat')).toHaveCount(1);
});

test('an attention-only card has no dot until it asks', async ({ page }) => {
  await layout(page, [{ id: 'cpu', type: 'stat', options: { metric: 'cpu' } }, html('alert', { attentionOnly: true }), { id: 'clock', type: 'clock' }]);
  await expect(active(page).locator('.w-stat')).toHaveCount(1);
  await expect(page.locator('.stack-dot:not([hidden])')).toHaveCount(2);
  await page.locator('.stack-dot').nth(2).click();
  await expect(active(page).locator('.w-clock')).toHaveCount(1);
  await page.locator('.stack-dot').nth(0).click();
  const alert = await card(page, 0);
  await alert.evaluate(() => phonebox.attention(true));
  await expect(active(page).locator('.w-html')).toHaveCount(1);
  await expect(page.locator('.stack-dot:not([hidden])')).toHaveCount(3);
  await alert.evaluate(() => phonebox.attention(false));
  await expect(active(page).locator('.w-stat')).toHaveCount(1);
  await expect(page.locator('.stack-dot:not([hidden])')).toHaveCount(2);
});

test('rotation skips an attention-only card that is not asking', async ({ page }) => {
  await page.clock.install();
  await layout(page, [{ id: 'cpu', type: 'stat', options: { metric: 'cpu' } }, html('alert', { attentionOnly: true }), { id: 'clock', type: 'clock' }], { interval: 3 });
  await expect(page.locator('.stack-item').nth(0)).toHaveClass(/active/);
  await page.clock.runFor(4_000);
  await expect(page.locator('.stack-item').nth(2)).toHaveClass(/active/);
  await page.clock.runFor(4_000);
  await expect(page.locator('.stack-item').nth(0)).toHaveClass(/active/);
  await expect(page.locator('.stack-item.active')).toHaveCount(1);
});

test('a stack of one attention-only card shows nothing until the card asks', async ({ page }) => {
  await layout(page, [html('alert', { attentionOnly: true })]);
  await expect(active(page)).toHaveCount(0);
  const alert = await card(page, 0);
  await alert.evaluate(() => phonebox.attention(true));
  await expect(active(page).locator('.w-html')).toHaveCount(1);
  await alert.evaluate(() => phonebox.attention(false));
  await expect(active(page)).toHaveCount(0);
});

test('when two cards ask, stack order wins, and the other follows when the first lets go', async ({ page }) => {
  await layout(page, [{ id: 'cpu', type: 'stat', options: { metric: 'cpu' } }, html('first'), html('second')]);
  const first = await card(page, 0), second = await card(page, 1);
  await second.evaluate(() => phonebox.attention(true));
  await expect(page.locator('.stack-item').nth(2)).toHaveClass(/active/);
  await first.evaluate(() => phonebox.attention(true));
  await expect(page.locator('.stack-item').nth(1)).toHaveClass(/active/);
  await first.evaluate(() => phonebox.attention(false));
  await expect(page.locator('.stack-item').nth(2)).toHaveClass(/active/);
  await second.evaluate(() => phonebox.attention(false));
  await expect(page.locator('.stack-item').nth(0)).toHaveClass(/active/);
});

test('a dot still shows another card while one asks, and rotation waits until it lets go', async ({ page }) => {
  await page.clock.install();
  await layout(page, [{ id: 'cpu', type: 'stat', options: { metric: 'cpu' } }, html('alert'), { id: 'clock', type: 'clock' }], { interval: 3 });
  const alert = await card(page, 0);
  await alert.evaluate(() => phonebox.attention(true));
  await expect(page.locator('.stack-item').nth(1)).toHaveClass(/active/);
  await page.clock.runFor(30_000);
  await expect(page.locator('.stack-item').nth(1)).toHaveClass(/active/);
  await page.locator('.stack-dot').nth(2).click();
  await expect(page.locator('.stack-item').nth(2)).toHaveClass(/active/);
  await page.clock.runFor(30_000);
  await expect(page.locator('.stack-item').nth(2)).toHaveClass(/active/);
  await alert.evaluate(() => phonebox.attention(false));
  await expect(page.locator('.stack-item').nth(0)).toHaveClass(/active/);
  await page.clock.runFor(5_000);
  await expect(page.locator('.stack-item').nth(0)).not.toHaveClass(/active/);
});

test('an attention-only card picked by hand that lets go gives way to the card that still asks', async ({ page }) => {
  await layout(page, [{ id: 'cpu', type: 'stat', options: { metric: 'cpu' } }, html('first'), html('second', { attentionOnly: true }), { id: 'clock', type: 'clock' }]);
  const first = await card(page, 0), second = await card(page, 1);
  await first.evaluate(() => phonebox.attention(true));
  await second.evaluate(() => phonebox.attention(true));
  await expect(page.locator('.stack-item').nth(1)).toHaveClass(/active/);
  await page.locator('.stack-dot').nth(2).click();
  await expect(page.locator('.stack-item').nth(2)).toHaveClass(/active/);
  await second.evaluate(() => phonebox.attention(false));
  await expect(page.locator('.stack-item').nth(1)).toHaveClass(/active/);
});

test('a card that shows a web address cannot be attention-only, so it is not hidden for good', async ({ page }) => {
  await page.route('https://example.com/**', (route) => route.fulfill({ contentType: 'text/html', body: '<p>web</p>' }));
  await layout(page, [{ id: 'cpu', type: 'stat', options: { metric: 'cpu' } }, { id: 'web', type: 'html', attentionOnly: true, options: { url: 'https://example.com/' } }]);
  await expect(page.locator('.stack-dot:not([hidden])')).toHaveCount(2);
  await page.locator('.stack-dot').nth(1).click();
  await expect(page.locator('.stack-item').nth(1)).toHaveClass(/active/);
});

test('outside a stack the call does nothing', async ({ page }) => {
  const errors = []; page.on('pageerror', (e) => errors.push(String(e)));
  await page.goto('/panel/style.css');
  await page.evaluate(() => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [], pages: [{ id: 'test', title: 'Test', enabled: true,
      widgets: [{ id: 'h', type: 'html', x: 0, y: 0, w: 6, h: 4, options: { html: '<p>alone</p>' } }] }] }));
  });
  await page.goto('/panel/');
  const frame = await (await page.locator('iframe.html-frame').elementHandle()).contentFrame();
  await expect.poll(() => frame.evaluate(() => typeof window.phonebox?.attention)).toBe('function');
  await frame.evaluate(() => { phonebox.attention(true); phonebox.attention(false); });
  await expect(page.locator('.w-html')).toBeVisible();
  expect(errors).toEqual([]);
});

test('the card settings offer "Only when it asks for attention" for Custom HTML cards and save it', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 860 });
  await page.goto('/settings/#general');
  await expect(page.locator('#save')).toBeVisible();
  await page.evaluate(() => {
    const c = JSON.parse(localStorage.getItem('pb-demo-config'));
    c.pages = [{ id: 'sp', title: 'Stack', enabled: true, widgets: [{ id: 'st', type: 'stack', x: 0, y: 0, w: 6, h: 4,
      options: { widgets: [{ id: 'cpu', type: 'stat', enabled: true, options: {} }, { id: 'alert', type: 'html', enabled: true, options: { html: '<p>a</p>' } },
        { id: 'web', type: 'html', enabled: true, options: { url: 'https://example.com/' } }] } }] }];
    localStorage.setItem('pb-demo-config', JSON.stringify(c));
  });
  await page.reload();
  await page.goto('/settings/#pages');
  await page.locator('#canvas .wb').first().click();
  // a web page by address gets no window.phonebox, so it cannot ask
  await page.locator('.stack-row').nth(2).click();
  await expect(page.locator('.stack-sub-config')).toBeVisible();
  await expect(page.locator('.stack-attention-only')).toBeHidden();
  await page.locator('.stack-row').nth(0).click();
  await expect(page.locator('.stack-sub-config')).toBeVisible();
  await expect(page.locator('.stack-attention-only')).toHaveCount(0);
  await page.locator('.stack-row').nth(1).click();
  await page.locator('.stack-attention-only').check();
  await page.keyboard.press('Control+s');
  await expect(page.locator('#save')).toBeDisabled();
  const cards = await page.evaluate(() => JSON.parse(localStorage.getItem('pb-demo-config')).pages[0].widgets[0].options.widgets);
  expect(cards.map((c) => c.attentionOnly)).toEqual([undefined, true, undefined]);

  // giving the card a web address takes the mark away: such a page cannot ask, so it must not stay hidden for good
  await page.locator('.stack-sub-config').getByText(/Web page address/).locator('xpath=following::input[1]').fill('https://example.com/');
  await page.keyboard.press('Tab');
  await expect(page.locator('.stack-attention-only')).toBeHidden();
  await page.keyboard.press('Control+s');
  await expect(page.locator('#save')).toBeDisabled();
  const after = await page.evaluate(() => JSON.parse(localStorage.getItem('pb-demo-config')).pages[0].widgets[0].options.widgets);
  expect(after[1].attentionOnly).toBeUndefined();
});

test('dropping a widget onto the stack keeps the attention-only mark of the other cards', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 860 });
  await page.goto('/settings/#general');
  await expect(page.locator('#save')).toBeVisible();
  await page.evaluate(() => {
    const c = JSON.parse(localStorage.getItem('pb-demo-config'));
    c.pages = [{ id: 'sp', title: 'Stack', enabled: true, widgets: [{ id: 'st', type: 'stack', x: 0, y: 0, w: 6, h: 4,
      options: { widgets: [{ id: 'alert', type: 'html', enabled: true, attentionOnly: true, options: { html: '<p>a</p>' } }] } }] }];
    localStorage.setItem('pb-demo-config', JSON.stringify(c));
  });
  await page.reload();
  await page.goto('/settings/#pages');
  await expect(page.locator('#canvas .wb').first()).toBeVisible();
  const cards = await page.evaluate(() => {
    const dt = new DataTransfer();
    dt.setData('application/phonebox-widget-type', 'clock');
    document.querySelector('#canvas .wb').dispatchEvent(new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer: dt }));
    return cfg.pages[0].widgets[0].options.widgets.map((c) => [c.type, c.attentionOnly]);
  });
  expect(cards).toEqual([['html', true], ['clock', undefined]]);
});

test('a card whose page reloads lets go of its attention', async ({ page }) => {
  await layout(page, [{ id: 'cpu', type: 'stat', options: { metric: 'cpu' } }, html('alert')]);
  await expect(active(page).locator('.w-stat')).toHaveCount(1);
  const alert = await card(page, 0);
  await alert.evaluate(() => phonebox.attention(true));
  await expect(active(page).locator('.w-html')).toHaveCount(1);
  // the new document has not asked: the card shown before comes back
  await alert.evaluate(() => location.reload());
  await expect(active(page).locator('.w-stat')).toHaveCount(1);
});
