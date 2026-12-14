// #340: the paired computers in the page overview get a row of their own with larger buttons, each with the icon and
// colour picked on this phone. Holding one opens the picker; the app keeps the choice (bridge.setPcLook), not the agent.
const { test, expect } = require('@playwright/test');

const PCS = [
  { id: 'a', name: 'Gaming PC', active: true, icon: '🎮', color: '#22c55e' },
  { id: 'b', name: 'Work laptop', active: false },
  { id: 'c', name: 'Debian server', active: false },
];

/** The panel inside a stand-in app with [pcs]; [look] false leaves out setPcLook (iOS, or an app from before #340). */
async function openOverview(page, { pcs = PCS, look = true } = {}) {
  await page.addInitScript(({ pcs, look }) => {
    window.__phoneboxKey = 'pb-key-test';
    window.__pcs = pcs;
    window.__selected = [];
    window.__looks = [];
    window.Android = {
      battery: () => '{}', version: () => 'test', haptic() {}, buzz() {}, setBrightness() {}, setVolumeKeys() {}, is24Hour: () => true,
      transport: () => 'wifi',
      pcs: (key) => (key === 'pb-key-test' ? JSON.stringify(window.__pcs) : '[]'),
      selectPc: (key, id) => { if (key === 'pb-key-test') window.__selected.push(id); },
    };
    if (look) {
      window.Android.setPcLook = (key, id, icon, color) => {
        window.__looks.push([id, icon, color]);
        window.__pcs = window.__pcs.map((p) => (p.id === id ? { ...p, icon: icon || undefined, color: color || undefined } : p));
        return true;
      };
    }
  }, { pcs, look });
  await page.goto('/panel/style.css');
  await page.evaluate(() => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [], display: { language: 'en' },
      pages: [{ id: 'one', title: 'One', enabled: true, widgets: [
        { id: 'n1', type: 'note', x: 0, y: 0, w: 6, h: 3, options: { text: 'loaded', color: '#fbbf24' } },
      ] }],
    }));
  });
  await page.goto('/panel/');
  await expect(page.locator('.note-t')).toHaveText('loaded');
  await page.waitForFunction(() => typeof window.openOverview === 'function');
  await page.evaluate(() => window.openOverview());
  await expect(page.locator('#overview')).toBeVisible();
}

async function hold(page, locator) {
  await locator.click({ trial: true }); // waits until the overview has finished moving in, so the press lands on the button
  const box = await locator.boundingBox();
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.down();
  await page.waitForTimeout(650);
  await page.mouse.up();
}

test('the computers have a row of their own with larger buttons, each with its icon and colour', async ({ page }) => {
  await openOverview(page);
  await expect(page.locator('.ov-head #ovPcs')).toHaveCount(0);
  const pcs = page.locator('#ovPcs .ov-pc');
  await expect(pcs).toHaveText(['Gaming PC', 'Work laptop', 'Debian server']);
  await expect(pcs.nth(0)).toHaveClass(/\bon\b/);
  await expect(pcs.nth(0).locator('svg.ico')).toHaveAttribute('data-icon', 'gamepad-2');
  await expect(pcs.nth(1).locator('svg.ico')).toHaveAttribute('data-icon', 'monitor');
  expect(await pcs.nth(0).evaluate((b) => b.style.getPropertyValue('--ambient'))).toBe('34, 197, 94');
  expect((await pcs.nth(1).boundingBox()).height).toBeGreaterThan((await page.locator('#ovRules').boundingBox()).height);
  await pcs.nth(2).click();
  await expect.poll(() => page.evaluate(() => window.__selected)).toEqual(['c']);
});

test('holding a computer picks its icon and colour, saved by the app on each tap', async ({ page }) => {
  await openOverview(page);
  const laptop = page.locator('#ovPcs .ov-pc').nth(1);
  await hold(page, laptop);
  const picker = page.locator('.pc-look');
  await expect(picker.locator('h2')).toHaveText('Icon and colour · Work laptop');
  expect(await page.evaluate(() => window.__selected)).toEqual([]); // the hold doesn't also switch

  await picker.locator('[aria-label="💻"]').click();
  await picker.locator('[aria-label="Colour 5"]').click();
  expect(await page.evaluate(() => window.__looks)).toEqual([['b', '💻', ''], ['b', '💻', '#3b82f6']]);
  await expect(picker.locator('[aria-label="💻"]')).toHaveAttribute('aria-pressed', 'true');
  await expect(laptop.locator('svg.ico')).toHaveAttribute('data-icon', 'laptop');

  await picker.locator('[aria-label="Default"]').first().click(); // the monitor again
  expect((await page.evaluate(() => window.__looks)).at(-1)).toEqual(['b', '', '#3b82f6']);
  await page.locator('.session-backdrop').click({ position: { x: 5, y: 5 } });
  await expect(picker).toHaveCount(0);
  await expect(page.locator('#overview')).toBeVisible();
});

test('the picker opens from the keyboard and keeps focus inside it, then gives it back', async ({ page }) => {
  await openOverview(page);
  const laptop = page.locator('#ovPcs .ov-pc').nth(1);
  await laptop.focus();
  await laptop.dispatchEvent('contextmenu'); // the Menu key or Shift+F10
  const picker = page.locator('.pc-look');
  await expect(picker).toBeVisible();
  expect(await page.evaluate(() => window.__selected)).toEqual([]);
  expect(await page.evaluate(() => document.activeElement.getAttribute('aria-label'))).toBe('Default'); // the chosen icon

  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter'); // the next icon, 💻
  expect(await page.evaluate(() => document.activeElement.getAttribute('aria-label'))).toBe('💻');
  await picker.locator('[aria-label="Colour 2"]').click();
  expect(await page.evaluate(() => document.activeElement.getAttribute('aria-label'))).toBe('Colour 2');

  await page.keyboard.press('Escape'); // closes the picker only
  await expect(picker).toHaveCount(0);
  await expect(page.locator('#overview')).toBeVisible();
  expect(await page.evaluate(() => document.activeElement.dataset.id)).toBe('b');
  await page.keyboard.press('Enter'); // a plain activation still switches
  await expect.poll(() => page.evaluate(() => window.__selected)).toEqual(['b']);
});

test('closing the picker without a choice leaves the computer usable from the keyboard', async ({ page }) => {
  await openOverview(page);
  const laptop = page.locator('#ovPcs .ov-pc').nth(1);
  await hold(page, laptop); // released over the picker, so the button never gets its click
  await expect(page.locator('.pc-look')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.locator('.pc-look')).toHaveCount(0);
  await laptop.focus();
  await laptop.dispatchEvent('contextmenu'); // the Menu key still opens the picker
  await expect(page.locator('.pc-look')).toBeVisible();
  await page.keyboard.press('Escape');
  await page.keyboard.press('Enter'); // and Enter switches
  await expect.poll(() => page.evaluate(() => window.__selected)).toEqual(['b']);
});

test('an app without setPcLook keeps the larger buttons, and a hold is just a tap', async ({ page }) => {
  await openOverview(page, { look: false });
  const pcs = page.locator('#ovPcs .ov-pc');
  await hold(page, pcs.nth(1));
  await expect(page.locator('.pc-look')).toHaveCount(0);
  await expect.poll(() => page.evaluate(() => window.__selected)).toEqual(['b']);
});

test('with one paired computer there is no row', async ({ page }) => {
  await openOverview(page, { pcs: [PCS[0]] });
  await expect(page.locator('#ovPcs')).toBeHidden();
});
