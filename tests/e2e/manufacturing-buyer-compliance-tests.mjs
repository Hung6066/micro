import { expect, test } from '@playwright/test';
import { assertE2eCredentials } from './config/credentials.js';

// Bộ Công Thương checklist for the buyer storefront.
// Public part: merchant identity and policy pages (safe against any environment).
// Order journey: places, cancels and complains about a REAL order, so it only runs with E2E_ALLOW_ORDERS=1 and
// buyer test credentials (E2E_EMAIL / E2E_PASSWORD). Point BUYER_APP_URL at a test environment, not production.
const buyerUrl = process.env.BUYER_APP_URL ?? 'http://localhost:4205';
const email = process.env.E2E_EMAIL;
const password = process.env.E2E_PASSWORD;
const allowOrders = process.env.E2E_ALLOW_ORDERS === '1';

const policyPaths = [
  '/dieu-khoan-su-dung',
  '/chinh-sach/dat-hang',
  '/chinh-sach/thanh-toan',
  '/chinh-sach/van-chuyen',
  '/chinh-sach/doi-tra-hoan-tien',
  '/chinh-sach/xu-ly-hang-loi',
  '/chinh-sach/khieu-nai',
  '/chinh-sach/bao-mat',
];

test.describe('buyer storefront merchant identity and policies @buyer-app @moit', () => {
  test('footer and contact page identify the merchant', async ({ page }) => {
    await page.goto(buyerUrl);
    await page.evaluate(() => localStorage.setItem('hh-locale', 'vi'));
    await page.reload();
    const footer = page.locator('footer');
    for (const text of ['CÔNG TY TNHH NACOMS', '1201671874', 'Kim Sơn', 'Đồng Tháp', 'nacomsvn@gmail.com', '0912']) {
      await expect(footer).toContainText(text);
    }
    for (const path of policyPaths) {
      await expect(footer.locator(`a[href="${path}"]`).first()).toBeVisible();
    }
    await page.goto(`${buyerUrl}/lien-he`);
    await expect(page.getByTestId('legal-contact')).toContainText('1201671874');
  });

  test('every policy page shows its effective date and version', async ({ page }) => {
    for (const path of policyPaths) {
      await page.goto(`${buyerUrl}${path}`);
      await expect(page.locator('body')).toContainText('04/12/2026');
      await expect(page.locator('body')).toContainText('2026-12-04');
    }
  });

  test('newsletter signup needs explicit consent and offers unsubscribe', async ({ page }) => {
    await page.goto(buyerUrl);
    const consent = page.locator('app-newsletter-signup input[type="checkbox"]');
    await expect(consent).not.toBeChecked();
    await expect(page.locator('app-newsletter-signup a[href="/huy-nhan-tin"]')).toBeVisible();
    await page.goto(`${buyerUrl}/huy-nhan-tin`);
    await expect(page.getByTestId('newsletter-unsubscribe').locator('form')).toBeVisible();
  });
});

test.describe('buyer order journey @buyer-app @moit', () => {
  test('sign in, cart, address, shipping, payment, review, confirm, look up, cancel, complain', async ({ page }) => {
    if (!assertE2eCredentials(email, password) || !allowOrders) {
      test.skip(true, 'Set E2E_EMAIL, E2E_PASSWORD and E2E_ALLOW_ORDERS=1 against a test environment.');
    }
    const serverErrors = [];
    page.on('response', (response) => { if (response.status() >= 500) serverErrors.push(`${response.status()} ${response.url()}`); });

    await page.goto(`${buyerUrl}/auth/login`);
    await page.locator('app-login button.fx-btn-primary').click();
    await page.waitForURL(/\/Account\/Login/);
    await page.locator('#email').fill(email);
    await page.locator('#password').fill(password);
    await page.getByRole('button', { name: /Sign in|Đăng nhập/i }).first().click();
    await page.waitForURL(`${buyerUrl}/catalog`);
    await page.evaluate(() => localStorage.setItem('hh-locale', 'vi'));

    // Cart: open the first product and add it.
    await page.goto(`${buyerUrl}/catalog`);
    await page.locator('a[href^="/catalog/"]').first().click();
    await expect(page.getByTestId('food-label')).toBeVisible();
    await page.getByRole('button', { name: /Thêm vào giỏ|Add to cart/i }).first().click();
    await page.goto(`${buyerUrl}/cart`);

    // Address in the new two-level format; the fee appears once a province is chosen.
    const details = page.getByTestId('checkout-details');
    const otherAddress = details.locator('select[name="shippingAddressId"]');
    if (await otherAddress.count()) await otherAddress.selectOption('');
    await details.locator('input[name="addressLine"]').fill('Ấp Tây');
    await details.locator('input[name="ward"]').fill('Xã Kim Sơn');
    await details.locator('select[name="province"]').selectOption('Đồng Tháp');
    await expect(page.locator('.summary')).toContainText('₫');
    await details.locator('input[name="paymentMethod"][value="cod"]').check();
    await details.getByRole('button', { name: /xem lại đơn hàng|review the order/i }).click();

    // Review: lines, shipping, total, address, payment; the order button needs the terms.
    const review = page.getByTestId('checkout-review');
    await expect(review).toContainText('Đồng Tháp');
    await expect(review).toContainText(/COD|khi nhận hàng/);
    const place = page.getByTestId('place-order');
    await expect(place).toBeDisabled();
    await expect(place).toContainText(/cam kết thanh toán|obliged to pay/);
    await review.locator('input[name="acceptTerms"]').check();
    await place.click();

    // Confirmation: order page with shipping, payment and the terms version; then cancel and complain.
    await page.waitForURL(/\/orders\/[0-9a-f-]{36}/);
    await expect(page.locator('body')).toContainText('2026-12-04');
    page.once('dialog', (dialog) => dialog.accept());
    await page.getByTestId('cancel-order').click();
    await expect(page.locator('body')).toContainText(/Đã hủy|cancelled/i);
    const complaint = page.getByTestId('order-complaint');
    await complaint.locator('textarea[name="complaintMessage"]').fill('Kiểm thử tự động: khiếu nại về đơn hàng đã hủy.');
    await complaint.getByRole('button', { name: /Gửi khiếu nại|Send complaint/i }).click();
    await expect(complaint).toContainText(/đã nhận khiếu nại|received complaint/i);
    await page.goto(`${buyerUrl}/khieu-nai-cua-toi`);
    await expect(page.getByTestId('buyer-complaints')).toContainText('Kiểm thử tự động');

    expect(serverErrors).toEqual([]);
  });
});
