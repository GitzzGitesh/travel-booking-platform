import { randomUUID } from 'node:crypto';
import { expect } from '@playwright/test';
import { test } from '../../support/test';
import {
  requireDatabase,
  routeApiToBackend,
  signInCustomerForDevelopment,
} from '../../support/api';
import {
  collectPageErrors,
  expectNoAccessibilityViolations,
} from '../../support/page-checks';

// The sign-in page and the session (ADR 0052, C2) on the production build against the E2E Api, which has no customer
// tenant: sign-in is unavailable there (F-132). The signed-in journeys use the Api's Development stand-in.
test.describe('customer sign-in', () => {
  test.beforeEach(async ({ page }) => {
    await routeApiToBackend(page);
  });

  test('without a tenant the sign-in page says sign-in is unavailable (F-132)', async ({
    page,
  }) => {
    const errors = collectPageErrors(page);

    await page.goto('/sign-in?error=cancelled&returnUrl=%2Ftrips');

    await expect(page).toHaveTitle('Sign in | Ahlan Trips');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Welcome back');
    await expect(page.getByRole('alert')).toContainText('Sign-in was cancelled');
    await page.getByText('Create account').click();
    await page.getByRole('button', { name: 'Create account' }).click();
    await expect(page.getByRole('alert')).toContainText(
      'Sign-in is not available right now',
    );
    await expect(page).toHaveURL(/\/sign-in/); // it goes nowhere
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute(
      'content',
      'noindex',
    );
    await expectNoAccessibilityViolations(page);
    expect(errors).toEqual([]);
  });

  test('a sign-in button elsewhere opens the sign-in page, returning to that page', async ({
    page,
  }) => {
    await page.goto('/trips');

    await page
      .getByRole('main')
      .getByRole('button', { name: 'Sign in' })
      .click();

    await expect(page).toHaveURL(/\/sign-in\?returnUrl=%2Ftrips$/);
  });

  test('a session that ends mid-page keeps the page and offers to sign in again (F-130)', async ({
    page,
  }) => {
    test.slow();
    requireDatabase();
    await page.goto('/');
    await signInCustomerForDevelopment(page, randomUUID());
    await page.goto('/account');
    await expect(
      page.getByRole('heading', { name: 'Your details' }),
    ).toBeVisible();

    // The session ends on the server's side (as after the idle timeout): the browser loses the HttpOnly cookie.
    await page.context().clearCookies({ name: '__Host-tb-customer' });
    await page.getByLabel('Contact email').fill('ada.testperson@example.com');
    await page.getByRole('button', { name: 'Save details' }).click();

    const notice = page.locator('.site-notice');
    await expect(notice).toContainText('Your session ended. Sign in again.');
    await expect(page).toHaveURL(/\/account$/);
    await expect(notice.getByRole('link', { name: 'Sign in' })).toHaveAttribute(
      'href',
      '/sign-in?returnUrl=%2Faccount',
    );
  });

  test('the account menu works from the keyboard and signs out', async ({
    page,
  }) => {
    test.slow();
    requireDatabase();
    await page.goto('/');
    await signInCustomerForDevelopment(page, randomUUID());
    await page.goto('/trips');

    const account = page
      .getByRole('banner')
      .getByRole('button', { name: 'Account' });
    await expect(account).toHaveAttribute('aria-expanded', 'false');
    await account.focus();
    await page.keyboard.press('Enter');
    await expect(account).toHaveAttribute('aria-expanded', 'true');
    const menu = page.locator('#account-menu-list');
    await expect(menu.getByRole('link', { name: 'My trips' })).toBeVisible();
    await expect(menu.getByRole('link', { name: 'Account' })).toBeVisible();
    await expectNoAccessibilityViolations(page);

    await page.keyboard.press('Tab');
    await page.keyboard.press('Escape');
    await expect(account).toHaveAttribute('aria-expanded', 'false');
    await expect(account).toBeFocused();

    await account.click();
    await menu.getByRole('button', { name: 'Sign out' }).click();

    // No tenant here, so sign-out ends at the local session and the page stays.
    await expect(
      page.getByRole('banner').getByRole('link', { name: 'Sign in' }),
    ).toBeVisible();
    const session = await page.evaluate(
      async () => (await fetch('/api/v1/session')).status,
    );
    expect(session).toBe(401);
  });
});
