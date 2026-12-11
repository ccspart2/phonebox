// Restart to apply after a new local port (#682): the page asks the agent where it comes back right before the
// restart, not from the status it showed (that can be from before the last save), and then opens that address.
const { test, expect } = require('@playwright/test');

test('restart opens the port saved last, not the one the page showed', async ({ page }) => {
  await page.goto('/settings/#s/system/localPort');
  await page.evaluate(async () => {
    const real = window.fetch;
    let port = 18765;
    window.__savedPort = (p) => { port = p; };
    window.fetch = async (input, init) => {
      const url = String(input);
      if (url.endsWith('/api/lan')) {
        const d = await (await real(input, init)).json();
        d.localPortRestart = port;
        return new Response(JSON.stringify(d), { headers: { 'Content-Type': 'application/json' } });
      }
      // the restart itself, and the new agent answering on its port
      if (url.endsWith('/api/restart') || url.startsWith('http://127.0.0.1:1876')) return new Response('{}');
      return real(input, init);
    };
    await loadInfo();
  });
  await expect(page.locator('#restartBtn')).toBeVisible();
  // another port was saved since the status was read
  await page.evaluate(() => window.__savedPort(18766));
  await page.route('http://127.0.0.1:18766/', (route) => route.fulfill({ contentType: 'text/html', body: '<title>moved</title>' }));
  await page.locator('#restartBtn').click();
  await expect(page).toHaveURL('http://127.0.0.1:18766/');
});

test('restart is not sent when the agent cannot say where it comes back', async ({ page }) => {
  await page.goto('/settings/#s/system/localPort');
  await page.evaluate(async () => {
    const real = window.fetch;
    let failLan = false;
    window.__failLan = () => { failLan = true; };
    window.__restarts = 0;
    window.fetch = async (input, init) => {
      const url = String(input);
      if (url.endsWith('/api/lan')) {
        if (failLan) return new Response('{}', { status: 500 });
        const d = await (await real(input, init)).json();
        d.localPortRestart = 18766;
        return new Response(JSON.stringify(d), { headers: { 'Content-Type': 'application/json' } });
      }
      if (url.endsWith('/api/restart')) { window.__restarts++; return new Response('{}'); }
      return real(input, init);
    };
    await loadInfo();
  });
  await expect(page.locator('#restartBtn')).toBeVisible();
  // the status the page showed still names a new port; the agent's answer is what fails
  await page.evaluate(() => window.__failLan());
  await page.locator('#restartBtn').click();
  await expect(page.locator('#toast')).toHaveText('Could not run it');
  // past the 1.5 s after which the page would start waiting for the agent
  await page.waitForTimeout(2000);
  expect(await page.evaluate(() => window.__restarts)).toBe(0);
  await expect(page).toHaveURL(/\/settings\//);
});
