import { randomUUID } from 'node:crypto';
import { expect, type Browser, type Page } from '@playwright/test';
import { test } from '../../support/test';
import {
  daysFromToday,
  e2eAdministratorAccount,
  e2eFinanceAccount,
  journeyTimeout,
  requireDatabase,
  routeApiToBackend,
  signInCustomerForDevelopment,
  signInStaffForDevelopment,
} from '../../support/api';
import { fillSearch, results } from '../../support/flight-search';
import {
  collectPageErrors,
  expectFitsEveryWidth,
  expectNoAccessibilityViolations,
} from '../../support/page-checks';

/** admin-web in its own browser context, signed in as this staff member, on the promo codes page. */
async function promoCodesAs(browser: Browser, account: string): Promise<Page> {
  const context = await browser.newContext({ baseURL: 'http://localhost:4300' });
  const page = await context.newPage();
  await routeApiToBackend(page);
  await page.goto('/');
  await signInStaffForDevelopment(page, account);
  await page.goto('/promo-codes');
  await expect(page.getByRole('heading', { level: 1, name: 'Promo codes' })).toBeVisible();
  return page;
}

/** "TND 1,234.500" as thousandths: the test's own arithmetic, never the page's. */
function thousandths(text: string | null): number {
  const digits = /([\d,]+)\.(\d{3})/.exec(text ?? '');
  if (!digits) {
    throw new Error(`No TND amount in "${text}".`);
  }
  return Number(digits[1].replaceAll(',', '') + digits[2]);
}

// CUS-26 (ADR 0054): one person proposes a code, another approves it, and a customer pays the discounted total. The
// capture of that amount runs in the Worker, which this suite does not start: PromoCodeApiTests covers it.
test('a promo code is proposed, approved by someone else, applied and paid with its discount', async ({
  page,
  browser,
}) => {
  test.setTimeout(journeyTimeout);
  requireDatabase();
  const code = `E2E-${randomUUID().slice(0, 8).toUpperCase()}`;

  const proposer = await promoCodesAs(browser, e2eAdministratorAccount);
  await proposer.getByRole('button', { name: 'Propose a promo code' }).click();
  await proposer.getByLabel('Code', { exact: true }).fill(code);
  await proposer.getByLabel('Currency (ISO code, such as TND)').fill('TND');
  await proposer.getByLabel('Percent (0.01 to 99.99)').fill('10');
  await proposer.getByLabel('Starts (UTC)').fill(`${daysFromToday(-1)}T00:00`);
  await proposer.getByLabel('Ends (UTC)').fill(`${daysFromToday(30)}T00:00`);
  await proposer.getByLabel('Uses in total').fill('5');
  await proposer.getByLabel('Ticket reference', { exact: true }).fill('E2E-PROMO');
  await expectNoAccessibilityViolations(proposer);
  await proposer.getByRole('button', { name: 'Propose', exact: true }).click();
  await expect(proposer.getByRole('status')).toContainText('once a different person approves it');
  await expect(proposer.getByRole('button', { name: 'Withdraw proposal' })).toBeVisible();
  await expect(proposer.getByRole('button', { name: 'Approve code' })).toHaveCount(0);
  await expectNoAccessibilityViolations(proposer);

  const approver = await promoCodesAs(browser, e2eFinanceAccount);
  await approver.getByRole('button', { name: `Open ${code}` }).click();
  await approver.getByLabel('Ticket reference to approve the code').fill('E2E-PROMO');
  await approver.getByRole('button', { name: 'Approve code' }).click();
  await expect(approver.getByRole('status')).toContainText(`${code} approved`);

  const errors = collectPageErrors(page);
  await routeApiToBackend(page);
  await page.goto('/');
  await signInCustomerForDevelopment(page, randomUUID());
  await page.reload();
  await fillSearch(page);
  await page.getByRole('button', { name: 'Search flights' }).click();
  await results(page).first().getByRole('button', { name: 'Select this flight' }).click();
  await page.getByRole('button', { name: 'Confirm price' }).click({ timeout: 30_000 });
  await page.getByRole('button', { name: 'Continue to booking' }).click();
  await page.getByLabel('Given names').fill('Ada');
  await page.getByLabel('Surname').fill('Testperson');
  await page.getByLabel('Date of birth').fill('1990-05-17');
  await page.getByLabel('Gender (as on the document)').selectOption('Female');
  await page.getByLabel('Email').fill('ada.testperson@example.com');
  await page.locator('#contact-phone').fill('20 123 456');
  await page.getByRole('button', { name: 'Continue to payment' }).click();

  const pay = page.getByRole('button', { name: /^Pay / });
  const full = thousandths(await pay.textContent());
  await page.getByText('Have a promo code?').click();
  await expectFitsEveryWidth(page);

  // Enter applies the code: it never pays. The code is not case sensitive.
  await page.getByLabel('Promo code').fill(code.toLowerCase());
  await page.getByLabel('Promo code').press('Enter');
  await expect(page.getByRole('button', { name: `Remove promo code ${code}` })).toBeFocused();
  await expect(page.locator('app-price-breakdown')).toContainText(`Discount (${code})`);
  const discounted = full - Math.round(full / 10);
  expect(thousandths(await pay.textContent())).toBe(discounted);
  await expectFitsEveryWidth(page);

  await page.getByRole('button', { name: `Remove promo code ${code}` }).click();
  await expect(page.getByText('Promo code removed.')).toBeVisible();
  expect(thousandths(await pay.textContent())).toBe(full);
  // The field stays open, so another code can be tried at once.
  await page.getByLabel('Promo code').fill(code);
  await page.getByRole('button', { name: 'Apply' }).click();
  await expect(page.locator('app-price-breakdown')).toContainText(`Discount (${code})`);

  await pay.click();
  await expect(page.locator('.summary')).toContainText('Confirmed', { timeout: 30_000 });
  expect(errors).toEqual([]);

  // Staff see the same total, its discount and the code.
  const orderId = page.url().split('/').pop()!;
  await proposer.goto(`/orders/${orderId}`);
  const makeUp = proposer.getByRole('table', { name: 'Price make-up per item' });
  await expect(makeUp).toContainText(code);
  const total = await makeUp.locator('tbody td').nth(5).textContent();
  expect(thousandths(total)).toBe(discounted);

  await proposer.goto('/promo-codes');
  await proposer.getByRole('button', { name: `Open ${code}` }).click();
  await expect(proposer.locator('.detail')).toContainText('1 of 5 held');
  await proposer.getByLabel('Ticket reference to retire the code').fill('E2E-PROMO');
  await proposer.getByRole('button', { name: 'Retire code' }).click();
  await expect(proposer.getByRole('status')).toContainText(`${code} retired`);
});

test('a code that is not usable gets one answer, and the customer can still pay', async ({
  page,
}) => {
  test.setTimeout(journeyTimeout);
  requireDatabase();
  await routeApiToBackend(page);
  await page.goto('/');
  await signInCustomerForDevelopment(page, randomUUID());
  await page.reload();
  await fillSearch(page);
  await page.getByRole('button', { name: 'Search flights' }).click();
  await results(page).first().getByRole('button', { name: 'Select this flight' }).click();
  await page.getByRole('button', { name: 'Confirm price' }).click({ timeout: 30_000 });
  await page.getByRole('button', { name: 'Continue to booking' }).click();
  await page.getByLabel('Given names').fill('Alan');
  await page.getByLabel('Surname').fill('Testperson');
  await page.getByLabel('Date of birth').fill('1985-01-02');
  await page.getByLabel('Gender (as on the document)').selectOption('Male');
  await page.getByLabel('Email').fill('alan.testperson@example.com');
  await page.locator('#contact-phone').fill('20 123 457');
  await page.getByRole('button', { name: 'Continue to payment' }).click();
  await page.getByText('Have a promo code?').click();
  for (const wrong of ['NO-SUCH-CODE', 'x!']) {
    await page.getByLabel('Promo code').fill(wrong);
    await page.getByRole('button', { name: 'Apply' }).click();
    await expect(page.getByRole('alert')).toHaveText('This code isn’t valid.');
  }
  await expectNoAccessibilityViolations(page);
  await expect(page.getByRole('button', { name: /^Pay / })).toBeEnabled();
});
