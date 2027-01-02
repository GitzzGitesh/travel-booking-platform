import { expect, test } from '@playwright/test';
import {
  e2eAdministratorAccount,
  e2eOperationsAccount,
  requireDatabase,
  routeApiToBackend,
  signInStaffForDevelopment,
} from '../../support/api';
import { expectNoAccessibilityViolations } from '../../support/page-checks';

// The operations journey against the real Api (ADR 0023): signed out, then a session cookie (the Development stand-in
// for the staff tenant), the booking queues and sign-out.
test.describe('admin-web operations', () => {
  test.beforeEach(async ({ page }) => {
    requireDatabase();
    await routeApiToBackend(page);
  });

  test('signs in, opens the booking queues and signs out', async ({ page, context }) => {
    await page.goto('/');
    const signIn = page.getByRole('link', { name: 'Sign in' });
    await expect(signIn).toHaveAttribute('href', '/api/admin/v1/session/sign-in?returnUrl=%2F');
    await expectNoAccessibilityViolations(page);

    await signInStaffForDevelopment(page, e2eOperationsAccount);
    const cookie = (await context.cookies()).find((c) => c.name === '__Host-tb-staff');
    expect(cookie).toMatchObject({ httpOnly: true, secure: true, sameSite: 'Strict' });
    expect(await page.evaluate(() => document.cookie)).not.toContain('tb-staff'); // not readable by script

    await page.reload();
    await expect(page.getByText(/^Signed in as staff:/)).toBeVisible();
    await page
      .getByRole('navigation', { name: 'Main' })
      .getByRole('link', { name: 'Booking queues' })
      .click();
    await expect(page.getByRole('heading', { level: 1, name: 'Booking queues' })).toBeVisible();
    await expect(page.getByRole('table').locator('caption')).toHaveText('Manual review');
    await page.getByRole('button', { name: 'Awaiting supplier confirmation' }).click();
    await expect(
      page.getByRole('button', { name: 'Awaiting supplier confirmation' }),
    ).toHaveAttribute('aria-pressed', 'true');
    await expect(page.getByRole('status')).toHaveCount(0);
    await expectNoAccessibilityViolations(page);

    await page
      .getByRole('navigation', { name: 'Main' })
      .getByRole('link', { name: 'Payment attempt reviews' })
      .click();
    await expect(
      page.getByRole('heading', { level: 1, name: 'Payment attempt reviews' }),
    ).toBeVisible();
    // Empty on a new database; one used before lists customers, each with a count of refusals.
    await expect(page.getByRole('table').getByRole('row').nth(1)).toHaveText(
      /^\s*(Nobody to review\.|\S+\s*\d+)\s*$/,
    );
    await expectNoAccessibilityViolations(page);
    // Operations hold no access permission: neither the link nor the page.
    await expect(page.getByRole('link', { name: 'Staff access' })).toHaveCount(0);

    await page.getByRole('button', { name: 'Sign out' }).click();
    await expect(page.getByRole('link', { name: 'Sign in' })).toBeVisible();
    await page.goto('/orders');
    await expect(page).toHaveURL(/\/$/); // signed out, the queues send you to the sign-in
  });

  test('an administrator requests a role change, which waits for a second administrator', async ({
    page,
  }) => {
    await page.goto('/');
    await signInStaffForDevelopment(page, e2eAdministratorAccount);
    await page.goto('/access');
    await expect(page.getByRole('heading', { level: 1, name: 'Staff access' })).toBeVisible();
    await expect(
      page.getByRole('cell', { name: 'Configuration (bootstrap)' }).first(),
    ).toBeVisible();
    await expectNoAccessibilityViolations(page);

    const account = crypto.randomUUID();
    await page.getByLabel('Entra object id (lowercase GUID)').fill(account);
    await page.getByLabel('Role').selectOption('Privacy');
    await page.getByLabel('Ticket reference', { exact: true }).fill('E2E-1');
    await page.getByRole('button', { name: 'Request', exact: true }).click();

    await expect(page.getByRole('status')).toContainText(
      'A different administrator must approve it',
    );
    const row = page.getByRole('row').filter({ hasText: account });
    await expect(row).toContainText('Grant Privacy');

    // The requester cannot approve their own request: the server refuses, and the page says why.
    await row.getByText('Decide').click();
    await row.getByLabel('Ticket reference to approve').fill('E2E-1');
    await row.getByRole('button', { name: 'Approve' }).click();
    await expect(page.locator('.alert-error')).toContainText('decides on their own request');
    await expectNoAccessibilityViolations(page);
  });
  // BO-1: the start page counts what waits in each queue; staff find orders by reference, or by date and status.
  test('the dashboard counts the queues, and the order search finds by date and status', async ({
    page,
  }) => {
    await page.goto('/');
    await signInStaffForDevelopment(page, e2eOperationsAccount);
    await page.reload();
    await expect(
      page.getByRole('heading', { level: 2, name: 'Waiting for a decision' }),
    ).toBeVisible();
    const manualReview = page.locator('[data-tile="ManualReview"]');
    await expect(manualReview.locator('.queue-count')).toHaveText(/^\d+\+?$/);
    await expectNoAccessibilityViolations(page);
    await page.locator('[data-tile="PendingConfirmation"]').click();
    await expect(page).toHaveURL(/\/orders\?queue=PendingConfirmation$/);
    await expect(page.getByRole('table').locator('caption')).toHaveText(
      'Awaiting supplier confirmation',
    );

    await page.getByRole('link', { name: 'More search options' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Find orders' })).toBeVisible();
    await expect(page.getByLabel('Traveller surname')).toBeVisible(); // Operations hold customers.read

    // Nothing to search by: refused in the page, before any call.
    await page.getByRole('button', { name: 'Search', exact: true }).click();
    await expect(page.getByRole('alert')).toContainText('a start date');

    const today = new Date().toISOString().slice(0, 10); // the server's days are UTC
    await page.getByLabel('Created from (UTC)').fill(today);
    await page.getByLabel('Item status').selectOption('AwaitingPayment');
    await page.getByRole('button', { name: 'Search', exact: true }).click();
    await expect(page).toHaveURL(new RegExp(`createdFrom=${today}&itemStatus=AwaitingPayment`));
    await expect(page.getByRole('status')).toHaveText(/order(s)? found|No orders match/);
    await expect(page.getByRole('table').locator('caption')).toHaveText('Search results');
    await expectNoAccessibilityViolations(page);

    // The search lives in the URL: a reload shows it again.
    await page.reload();
    await expect(page.getByLabel('Created from (UTC)')).toHaveValue(today);
    await expect(page.getByRole('status')).toHaveText(/order(s)? found|No orders match/);

    await page.getByRole('button', { name: 'Clear' }).click();
    await page.getByLabel('Booking reference (PNR) or order id').fill('NOSUCHREF1');
    await page.getByRole('button', { name: 'Search', exact: true }).click();
    await expect(page.getByRole('status')).toHaveText('No orders match.');
    await expect(page.getByRole('cell', { name: 'No orders match.' })).toBeVisible();

    // Operations hold no access permission: the directory is not offered.
    await page.goto('/staff');
    await expect(page).toHaveURL(/\/$/);
  });

  test('an administrator sees the staff directory and sets an Amadeus sign', async ({ page }) => {
    await page.goto('/');
    await signInStaffForDevelopment(page, e2eAdministratorAccount);
    await page.goto('/staff');
    await expect(page.getByRole('heading', { level: 1, name: 'Staff directory' })).toBeVisible();
    // The Development sign-in records a synthetic profile for the account ending in 02.
    const row = page.getByRole('row').filter({ hasText: 'Local staff 02' });
    await expect(row).toContainText('02@staff.test.invalid');
    await expectNoAccessibilityViolations(page);

    await row.getByRole('button', { name: 'Set sign for Local staff 02' }).click();
    await expect(page.getByLabel('Amadeus sign', { exact: true })).toBeFocused();
    await page.getByLabel('Amadeus sign', { exact: true }).fill('e2e02');
    await page.getByLabel('Ticket reference', { exact: true }).fill('E2E-1');
    await page.getByRole('button', { name: 'Save sign' }).click();
    await expect(page.getByRole('status')).toContainText(
      'Amadeus sign E2E02 saved for Local staff 02.',
    );
    await expect(row).toContainText('E2E02');
    await expectNoAccessibilityViolations(page);
  });
});
