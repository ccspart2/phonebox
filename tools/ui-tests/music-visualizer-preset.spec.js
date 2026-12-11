const { test, expect } = require('@playwright/test');

test('the Music visualizer preset adds all three widgets with lyrics lookup off', async ({ page }) => {
  await page.goto('/settings/#pages');
  const newPage = page.getByRole('button', { name: /New page$/ });
  await newPage.click();
  await page.locator('.tpl').filter({ hasText: 'Music visualizer' }).click();
  await page.locator('#save').click();
  await expect(page.locator('#toast')).toHaveText(/^Saved/);

  const added = await page.evaluate(() => JSON.parse(localStorage.getItem('pb-demo-config')).pages.at(-1));
  expect(added.title).toBe('Music visualizer');
  expect(added.widgets.map((widget) => widget.type)).toEqual(['media', 'spectrum', 'lyrics']);
  expect(added.widgets.find((widget) => widget.type === 'lyrics').options?.lookup).not.toBe(true);

  await page.goto('/panel/');
  const panel = page.locator(`#pager > [data-id="${added.id}"]`);
  await expect(panel).toBeAttached();
  await page.evaluate(async (id) => (await import('/panel/main.js')).gotoPageRef(id), added.id);
  const media = panel.locator('.w-media');
  const spectrum = panel.locator('.spec-canvas');
  const lyrics = panel.locator('.w-lyrics');
  await expect(media).toBeInViewport();
  await expect(spectrum).toBeInViewport();
  await expect(lyrics).toBeInViewport();
  await expect(lyrics.locator('.ly-note')).toHaveText('Turn on “Look up lyrics on LRCLIB” in this widget’s options');
});
