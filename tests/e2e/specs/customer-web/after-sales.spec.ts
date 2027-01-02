import { randomUUID } from 'node:crypto';
import { expect, type Browser, type Page } from '@playwright/test';
import { test } from '../../support/test';
import {
  e2eAdministratorAccount,
  e2eFinanceAccount,
  e2eOperationsAccount,
  journeyTimeout,
  requireDatabase,
  routeApiToBackend,
  signInCustomerForDevelopment,
  signInStaffForDevelopment,
} from '../../support/api';
import { continueToPayment, fillSearch, results, selectFlight } from '../../support/flight-search';
import { expectNoAccessibilityViolations } from '../../support/page-checks';
import { fillBirthAndGender, fillPassport } from '../../support/traveller';

/**
 * After a booking is paid: the customer cancels it, and a refund is approved by a second person (ADR 0027, 0029, 0037).
 * The charge and the refund are made by the Worker, as in production (playwright.config.ts starts it), so each is waited
 * for: a job runs every 5 to 30 seconds.
 */
const workerTimeout = 90_000;

/** Signs a new customer in, books and pays for the first flight found, and returns the order's id. */
async function bookFlight(page: Page): Promise<string> {
  await routeApiToBackend(page);
  await page.goto('/');
  await signInCustomerForDevelopment(page, randomUUID());
  await page.reload();
  await fillSearch(page);
  await page.getByRole('button', { name: 'Search flights' }).click();
  await selectFlight(page, results(page).first());
  await page.getByRole('button', { name: 'Confirm price' }).click({ timeout: 30_000 });
  await page.getByRole('button', { name: 'Continue to booking' }).click();
  await page.getByLabel('Given names').fill('Ada');
  await page.getByLabel('Surname').fill('Testperson');
  await fillBirthAndGender(page, '1990-05-17', 'Female');
  await fillPassport(page);
  await page.getByLabel('Email').fill('ada.testperson@example.com');
  await page.locator('#contact-phone').fill('20 123 456');
  await continueToPayment(page);
  await page.getByRole('button', { name: /^Pay / }).click();
  await expect(page.locator('.summary')).toContainText('Confirmed', { timeout: 30_000 });
  return page.url().split('/').pop()!;
}

/** admin-web in its own browser context, signed in as this staff member. */
async function staffAs(browser: Browser, account: string): Promise<Page> {
  const context = await browser.newContext({ baseURL: 'http://localhost:4300' });
  const page = await context.newPage();
  await routeApiToBackend(page);
  await page.goto('/');
  await signInStaffForDevelopment(page, account);
  await page.reload();
  return page;
}

/** Opens the order once its payment is charged: until then there is nothing to refund. */
async function openChargedOrder(staff: Page, orderId: string): Promise<void> {
  await staff.goto(`/orders/${orderId}`);
  await staff.locator('dl a[href^="/payments/"]').click();
  await staff.waitForURL(/\/payments\//); // before the first reload, which would otherwise stay on the order
  await expect(async () => {
    await staff.reload();
    await expect(staff.locator('dl.summary adm-status')).toHaveText(/Captured/, { timeout: 3_000 });
  }).toPass({ timeout: workerTimeout });
  await staff.goto(`/orders/${orderId}`);
  await expect(staff.getByText('No refund cases.')).toBeVisible();
}

const refundPanel = (staff: Page) =>
  staff.getByRole('region', { name: 'Cancellations and refunds' });

test.beforeEach(() => {
  test.setTimeout(journeyTimeout);
  requireDatabase();
});

test('a customer asks to cancel, staff cancel with the airline, and the customer sees the result', async ({
  page,
  browser,
}) => {
  const orderId = await bookFlight(page);
  await page.getByRole('button', { name: 'Ask to cancel this booking' }).click();
  await expect(page.getByText('You asked to cancel this booking')).toBeVisible();

  const staff = await staffAs(browser, e2eOperationsAccount);
  await staff.goto('/cancellation-requests');
  await expect(staff.getByRole('link', { name: orderId })).toBeVisible();
  await expectNoAccessibilityViolations(staff);
  await openChargedOrder(staff, orderId);
  const request = staff.getByRole('region', { name: "Customer's cancellation request" });
  await expect(request).toContainText('Open: asked on');

  const panel = refundPanel(staff);
  await panel.getByRole('radio', { name: 'Cancellation' }).check();
  await panel.getByRole('button', { name: 'Get the refund quote' }).click();
  await expect(panel.getByText('Refund if cancelled now:')).toBeVisible();
  await panel.getByRole('checkbox').check();
  await panel.getByLabel('Ticket reference', { exact: true }).fill('E2E-CANCEL');
  await expectNoAccessibilityViolations(staff);
  await panel.getByRole('button', { name: 'Open case' }).click();

  // The airline has cancelled: the request is complete, and the refund waits for a second person.
  await expect(panel.getByRole('heading', { name: /^Cancellation refund of/ })).toBeVisible();
  await expect(panel.getByRole('button', { name: 'Approve refund' })).toHaveCount(0);
  await staff.reload();
  await expect(request).toContainText('Completed: asked on');
  await staff.goto('/cancellation-requests');
  await expect(staff.getByText('Loading…')).toHaveCount(0);
  await expect(staff.getByRole('link', { name: orderId })).toHaveCount(0);

  await page.reload();
  await expect(page.locator('.summary')).toContainText('Cancelled');
  await expect(page.locator('.refund')).toContainText('We are processing your refund');
  await expect(page.getByRole('button', { name: 'Ask to cancel this booking' })).toHaveCount(0);
  await expectNoAccessibilityViolations(page);
});

test('a refund opened by one person is approved by another, and reaches the customer once', async ({
  page,
  browser,
}) => {
  const orderId = await bookFlight(page);

  // An administrator holds both permissions, and still cannot approve their own case.
  const opener = await staffAs(browser, e2eAdministratorAccount);
  await openChargedOrder(opener, orderId);
  const opened = refundPanel(opener);
  await opened.getByRole('radio', { name: 'Goodwill refund' }).check();
  await opened.getByLabel('Amount to refund').fill('5');
  await opened.getByLabel('Ticket reference', { exact: true }).fill('E2E-REFUND');
  await opened.getByRole('button', { name: 'Open case' }).click();
  const waiting = opened.getByRole('heading', {
    name: /^Goodwill refund of TND\s5\.000 waiting for approval$/,
  });
  await expect(waiting).toBeVisible();
  await opened.getByLabel('Ticket reference to approve the refund').fill('E2E-REFUND');
  await opened.getByRole('button', { name: 'Approve refund' }).click();
  await expect(opened.getByText('Nobody approves their own refund.')).toBeVisible();
  await expect(waiting).toBeVisible();
  await expectNoAccessibilityViolations(opener);

  const approver = await staffAs(browser, e2eFinanceAccount);
  await approver.goto('/refund-cases');
  await expectNoAccessibilityViolations(approver);
  await approver.getByRole('link', { name: orderId }).click();
  const decided = refundPanel(approver);
  await decided.getByLabel('Ticket reference to approve the refund').fill('E2E-REFUND');
  await decided.getByRole('button', { name: 'Approve refund' }).click();
  await expect(decided.getByText('Refund approved')).toBeVisible();
  await expect(decided.getByRole('button', { name: 'Approve refund' })).toHaveCount(0);

  // The Worker sends it, and the customer sees one refund of that amount on a booking that stays as it was.
  await expect(async () => {
    await page.reload();
    await expect(page.locator('.refund')).toContainText('Refunded on', { timeout: 3_000 });
  }).toPass({ timeout: workerTimeout });
  await expect(page.locator('.refund')).toHaveCount(1);
  await expect(page.locator('.refund-amount')).toHaveText(/^TND\s5\.000$/);
  await expect(page.locator('.summary')).toContainText('Confirmed');
  await expectNoAccessibilityViolations(page);
});
