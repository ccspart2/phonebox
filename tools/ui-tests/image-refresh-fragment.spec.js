const { test, expect } = require('@playwright/test');

for (const address of ['https://fixture.invalid/picture.svg#view', 'https://fixture.invalid/picture.svg?size=large#view', 'https://fixture.invalid/picture.svg?size=large']) {
  test(`image refresh reaches the server before the fragment: ${address}`, async ({ page }) => {
    await page.clock.install({ time: new Date('2026-12-08T12:00:00Z') });
    await page.addInitScript(url => {
      const config = JSON.stringify({ night: { enabled: false }, rules: [], shortcuts: [],
        pages: [{ id: 'images', title: 'Image', widgets: [
          { id: 'picture', type: 'image', x: 0, y: 0, w: 12, h: 6, options: { url, minutes: 1 } },
        ] }] });
      localStorage.setItem('cfg', config);
      localStorage.setItem('pb-demo-config', config);
    }, address);
    const requests = [];
    await page.route('https://fixture.invalid/**', route => {
      requests.push(route.request().url());
      return route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"/>' });
    });
    await page.goto('/panel/');
    const image = page.locator('.w-image img');
    await expect(image).toBeVisible();
    await expect.poll(() => requests.length).toBeGreaterThan(0);
    expect(new URL(requests[0]).searchParams.has('_t')).toBe(true);
    if (address.includes('?')) expect(new URL(requests[0]).searchParams.get('size')).toBe('large');
    expect(new URL(await image.getAttribute('src')).hash).toBe(new URL(address).hash);
    const firstTimestamp = new URL(requests[0]).searchParams.get('_t');
    await page.clock.fastForward(61_000);
    await expect.poll(() => requests.some(url => new URL(url).searchParams.get('_t') !== firstTimestamp)).toBe(true);
  });
}
