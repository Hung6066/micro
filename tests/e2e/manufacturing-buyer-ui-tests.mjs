import { expect, test } from '@playwright/test';

const buyerUrl = process.env.BUYER_APP_URL ?? 'http://localhost:4205';

test.describe('manufacturing buyer localization and theme @buyer-app', () => {
  test('switches locale and theme without losing readable control colours', async ({ page }) => {
    await page.goto(buyerUrl);
    await page.evaluate(() => localStorage.setItem('hh-locale', 'en-US'));
    await page.reload();

    await expect(page.locator('html')).toHaveAttribute('data-theme', /light|dark/);
    // The storefront shell renders its localized navigation before login.
    await expect(page.getByRole('link', { name: 'Home' }).first()).toBeVisible();

await page.getByRole('button', { name: /dark theme/i }).click();
await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');

const languageTrigger = page.locator('hh-language-switcher .hh-language-trigger');
await languageTrigger.focus();
await page.keyboard.press('Enter');
await page.getByRole('option', { name: /English/i }).click();
await expect(page.locator('html')).toHaveAttribute('lang', 'en');
await expect(page.getByRole('link', { name: 'Home' }).first()).toBeVisible();

const contrastToggle = page.getByRole('button', { name: /high contrast/i });
await contrastToggle.click();
await expect(page.locator('html')).toHaveAttribute('data-contrast', 'high');

    const search = page.locator('input[type="search"]');
    await expect(search).toHaveCSS('color', /rgb\(/);
    await expect(page.locator('.hero-slide--active h1')).toHaveCSS('color', 'rgb(255, 255, 255)');
  });

  test('handles an invalid callback without empty-token console errors', async ({ page }) => {
    const tokenErrors = [];
    page.on('console', (message) => {
      if (message.type() === 'error' && /token\s*['"]?\s*['"]?\s*is not valid/i.test(message.text())) {
        tokenErrors.push(message.text());
      }
    });

    await page.goto(`${buyerUrl}/auth/callback?code=invalid&state=invalid`);
    await expect.poll(() => page.url(), { timeout: 15_000 }).toContain('/auth/login');
    expect(tokenErrors).toEqual([]);
  });
});

test.describe('manufacturing buyer public storefront @buyer-app', () => {
  test('visitors browse the catalog, keep a cart and are asked to sign in only at checkout', async ({ page }) => {
    await page.goto(`${buyerUrl}/catalog`);
    await expect(page).toHaveURL(/\/catalog/);
    const firstCard = page.locator('app-product-card').first();
    await expect(firstCard).toBeVisible({ timeout: 15_000 });

    await firstCard.locator('a.card__name').click();
    await expect(page.locator('[data-testid="buyer-product-detail"] h1')).toBeVisible();
    await page.locator('.buy__add').click();
    await expect(page.locator('.cart-btn__badge')).toBeVisible();

    await page.goto(`${buyerUrl}/cart`);
    await expect(page.locator('.line')).toHaveCount(1);
    await expect(page.locator('.summary__cta')).toContainText(/sign in|đăng nhập/i);
  });
});
