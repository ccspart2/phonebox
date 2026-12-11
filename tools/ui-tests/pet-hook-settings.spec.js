// The Pet widget's Claude Code hook has its own row in Settings › AI, apart from the approval hook: off until installed,
// with its own state and button, in the interface language.
const { test, expect } = require('@playwright/test');

async function seed(page, language) {
  await page.goto('/panel/style.css');
  await page.evaluate((c) => localStorage.setItem('pb-demo-config', JSON.stringify(c)), {
    display: { language, theme: 'default' },
    pages: [],
  });
  await page.goto('/settings/#general');
}

test('the Pet hook has its own row, not installed until asked', async ({ page }) => {
  await seed(page, 'en');
  await expect(page.locator('#petHookBtn')).toHaveText('Install hook');
  await expect(page.locator('#petHookState')).toHaveText('Not installed');
  await expect(page.locator('#petHookBtn')).not.toHaveAttribute('data-installed', '1');
  // the approval hook keeps its own button
  await expect(page.locator('#claudeHookBtn')).toHaveCount(1);
});

test('the Pet hook row is translated', async ({ page }) => {
  await seed(page, 'pt-BR');
  await expect(page.locator('[data-i18n="s.pet.hook"]')).toHaveText('Widget Mascote');
  await expect(page.locator('[data-i18n="s.pet.hookHint"]')).toContainText('Claude Code');
});
