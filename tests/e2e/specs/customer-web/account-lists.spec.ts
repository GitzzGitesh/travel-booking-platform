import { randomUUID } from 'node:crypto';
import { expect, type Page } from '@playwright/test';
import { test } from '../../support/test';
import {
  journeyTimeout,
  requireDatabase,
  routeApiToBackend,
  signInCustomerForDevelopment,
} from '../../support/api';
import { continueToPayment, fillSearch, results, selectFlight } from '../../support/flight-search';
import { expectFitsEveryWidth } from '../../support/page-checks';
import { fillBirthAndGender, fillPassport } from '../../support/traveller';

/** The account's lists against the real Api (ADR 0062): what is saved on one page is there on the others. */
test.beforeEach(async ({ page }) => {
  test.setTimeout(journeyTimeout);
  requireDatabase();
  await routeApiToBackend(page);
  await page.goto('/');
  await signInCustomerForDevelopment(page, randomUUID());
  await page.reload();
});

/** For looking at the pages by hand: set E2E_PICTURES to a folder. */
async function picture(page: Page, name: string): Promise<void> {
  if (process.env['E2E_PICTURES']) {
    for (const width of [390, 1440]) {
      await page.setViewportSize({ width, height: 900 });
      await page.screenshot({
        path: `${process.env['E2E_PICTURES']}/${name}-${width}.png`,
        fullPage: true,
      });
    }
  }
}

test('a saved flight and a price alert are found again in the account, and lead back to the search', async ({
  page,
}) => {
  await fillSearch(page);
  await page.getByRole('button', { name: 'Search flights' }).click();
  const heart = results(page).first().getByRole('button', { name: /to your wishlist$/ });
  await heart.click();
  await expect(heart).toHaveAttribute('aria-pressed', 'true');

  await page.getByRole('button', { name: 'Set a price alert' }).click();
  const alert = page.getByRole('dialog', { name: 'Price alert' });
  await alert.getByRole('button', { name: 'Set the alert' }).click();
  await expect(alert.getByText('Your alert is set.')).toBeVisible();
  await picture(page, 'results-alert');
  await alert.getByRole('link', { name: 'your price alerts' }).click();

  // The target is the lowest price of today, so it is reached.
  await expect(page.getByText('Price reached')).toBeVisible();
  await picture(page, 'alerts');
  await expectFitsEveryWidth(page);

  await page.getByRole('link', { name: 'Wishlist', exact: true }).click();
  await expect(page.getByText('Same price')).toBeVisible();
  await picture(page, 'wishlist');
  await expectFitsEveryWidth(page);
  await page.getByRole('link', { name: /^Book now/ }).click();
  await expect(page.getByLabel('From', { exact: true })).toHaveValue(/LHR|London/);
  await expect(page.getByRole('button', { name: /^Departure/ })).not.toContainText('Choose');
  await picture(page, 'search-again');

  await page.goBack();
  await page.getByRole('button', { name: /^Remove/ }).click();
  await expect(page.getByText('Nothing saved yet.')).toBeVisible();
});

test('a booking gives a notice to read, and is managed from its page; the wallet only previews', async ({
  page,
}) => {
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

  const wallet = page.getByRole('checkbox', { name: /^Use my wallet/ });
  await wallet.check();
  await expect(page.getByText('Preview only: the wallet cannot pay yet.')).toBeVisible();
  await picture(page, 'wallet-at-payment');
  await expectFitsEveryWidth(page);
  await page.getByRole('button', { name: /^Pay / }).click();
  await expect(page.locator('.summary')).toContainText('Confirmed', { timeout: 30_000 });

  const manage = page.getByRole('region', { name: 'Manage your booking' });
  await picture(page, 'booked');
  await manage.getByRole('button', { name: 'Change dates' }).click();
  const change = page.getByRole('dialog', { name: 'Change dates' });
  await change.getByLabel('New departure date').fill('2099-01-15');
  await expect(change.getByRole('link', { name: 'Write the email' })).toHaveAttribute(
    'href',
    /^mailto:.*2099-01-15/,
  );
  await picture(page, 'change-dates');
  await change.getByRole('button', { name: 'Close' }).click();
  await manage.getByRole('button', { name: 'Cancel, see refund' }).click();
  await expect(page.getByRole('region', { name: /cancel/i }).first()).toBeVisible();
  await expectFitsEveryWidth(page);

  await page.goto('/account/notifications');
  await expect(page.getByRole('link', { name: 'Booking confirmed' })).toBeVisible();
  await picture(page, 'notifications');
  await expectFitsEveryWidth(page);
  // Shown as read at once; the reload waits until the server has kept it.
  const kept = page.waitForResponse(
    (r) => r.url().endsWith('/read-notices') && r.request().method() === 'PUT',
  );
  await page.getByRole('button', { name: 'Mark all as read' }).click();
  await expect(page.getByText('0 unread')).toBeAttached();
  expect((await kept).ok()).toBe(true);
  await page.reload();
  await expect(page.getByRole('link', { name: 'Booking confirmed' })).toBeVisible();
  await expect(page.getByText('0 unread')).toBeAttached();

  await page.goto('/account/wallet');
  await expect(page.getByText('It holds no real money.')).toBeVisible();
  await picture(page, 'wallet');
  await expectFitsEveryWidth(page);
});

test('the account shows where it is signed in, and a deletion request can be taken back', async ({
  page,
}) => {
  await page.goto('/account');
  await expect(page.getByText('This device')).toBeVisible();
  await page.getByRole('button', { name: 'Ask to delete my account' }).click();
  await page
    .getByRole('dialog', { name: 'Delete your account?' })
    .getByRole('button', { name: 'Ask to delete it' })
    .click();
  await expect(page.getByText('You asked us to delete your account on')).toBeVisible();
  await picture(page, 'account');
  await expectFitsEveryWidth(page);
  await page.getByRole('button', { name: 'Keep my account' }).first().click();
  await expect(page.getByRole('button', { name: 'Ask to delete my account' })).toBeVisible();
});
