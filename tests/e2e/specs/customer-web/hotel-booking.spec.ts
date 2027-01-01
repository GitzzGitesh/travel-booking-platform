import { randomUUID } from 'node:crypto';
import { expect, type Page } from '@playwright/test';
import { test } from '../../support/test';
import {
  journeyTimeout,
  requireDatabase,
  routeApiToBackend,
  signInCustomerForDevelopment,
} from '../../support/api';
import {
  collectPageErrors,
  expectFitsEveryWidth,
  expectNoAccessibilityViolations,
  expectTripDocumentDownload,
} from '../../support/page-checks';
import { fillBirthAndGender } from '../../support/traveller';

/** A date `days` from today, as yyyy-mm-dd: the calendar's data-date. */
function inDays(days: number): string {
  const date = new Date();
  date.setDate(date.getDate() + days);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

async function searchParis(page: Page): Promise<void> {
  await page.getByLabel('Destination').fill('PAR');
  // The calendar opens on this month and the next, which always hold a stay three weeks out.
  await page.getByRole('button', { name: /^Check-in/ }).click();
  const calendar = page.locator('dialog.calendar');
  await calendar.locator(`button[data-date="${inDays(20)}"]`).click();
  await calendar.locator(`button[data-date="${inDays(23)}"]`).click();
  await expect(calendar).not.toBeVisible();
  await page.getByLabel('Adults').selectOption('1');
  await page.getByRole('button', { name: 'Search hotels' }).click();
}

test.describe('hotel search', () => {
  test('the hotel search page is prerendered, linked from the navigation and accessible', async ({
    page,
  }) => {
    const errors = collectPageErrors(page);
    await page.goto('/');
    // The home page's product switch (Flights, Hotels) sits on the search; the header shows it once scrolled past.
    await page.getByRole('navigation', { name: 'Search for' }).getByRole('link', { name: 'Hotels' }).click();

    await expect(page).toHaveURL(/\/hotels$/);
    await expect(page.getByRole('heading', { name: 'Search hotels' })).toBeVisible();
    await expectNoAccessibilityViolations(page);
    expect(errors).toEqual([]);
  });
});

// The hotel journey against the real Api and the deterministic mocks (ADR 0030): a signed-in customer selects a room,
// confirms its price and terms, names the guest and pays with a test method; the hotel confirms.
test.describe('hotel booking', () => {
  test.beforeEach(async ({ page }) => {
    test.setTimeout(journeyTimeout);
    requireDatabase();
    await routeApiToBackend(page);
  });

  test('a signed-in customer books a hotel stay end to end and sees the booking reference', async ({
    page,
  }) => {
    const errors = collectPageErrors(page);
    await page.goto('/hotels');
    await signInCustomerForDevelopment(page, randomUUID());
    await page.reload();
    // Signed in: the header shows the account menu, which holds "Sign out" (ADR 0052).
    await expect(page.getByRole('button', { name: 'Account', exact: true })).toBeVisible();

    await searchParis(page);
    const offers = page.locator('.offer');
    await expect(offers.first()).toBeVisible({ timeout: 30_000 });
    await expectNoAccessibilityViolations(page);
    const saved = page.waitForResponse((r) => r.url().endsWith('/api/v1/hotels/selected-offers'), {
      timeout: 30_000,
    });
    await offers.first().locator('button.select').click();
    await saved;
    await page.getByRole('button', { name: 'Confirm price' }).click();
    await expect(page.locator('.selection')).toContainText('Price confirmed with the hotel');

    await page.getByRole('button', { name: 'Continue to booking' }).click();
    await expect(page).toHaveURL(/\/booking\/[0-9a-f-]{36}$/);
    await expect(page.getByText('the lead guest (an adult) first')).toBeVisible();
    await expect(page.getByRole('link', { name: 'Back to hotels' })).toBeVisible();
    // CUS-28: each stage fits 360, 768 and 1440 px with no horizontal scroll, and passes axe at each width.
    await expectFitsEveryWidth(page);

    await page.getByLabel('Given names').fill('Ada');
    await page.getByLabel('Surname').fill('Testperson');
    await fillBirthAndGender(page, '1990-05-17', 'Female');
    await page.getByLabel('Email').fill('ada.testperson@example.com');
    // CUS-09: +216 stays preselected; only the national number is typed.
    await expect(page.getByRole('button', { name: 'Country code: Tunisia (+216)' })).toBeVisible();
    await page.locator('#contact-phone').fill('20 123 456');
    await page.getByRole('button', { name: 'Continue to payment' }).click();

    await expect(page.getByRole('heading', { name: 'Payment' })).toBeFocused();
    await expect(page.getByText('charged only once the hotel confirms')).toBeVisible();
    await expectFitsEveryWidth(page);
    await page.getByRole('button', { name: /^Pay / }).click();

    await expect(page.locator('.summary')).toContainText('Confirmed', { timeout: 30_000 });
    await expect(page.locator('.summary')).toContainText('Booking reference');
    await expect(page.locator('.summary .reference')).toContainText('MH');
    // CUS-15: what happens next, for a hotel stay.
    await expect(page.getByRole('heading', { name: 'What happens next' })).toBeVisible();
    await expect(page.locator('.next-steps')).toContainText(
      'give the hotel your booking reference',
    );
    await expectFitsEveryWidth(page);

    // CUS-16, CUS-28: the stay's itinerary, then the signed-in trips list, at every width.
    await page.goto(`${page.url()}/itinerary`);
    await expect(page.getByRole('heading', { name: 'Itinerary', level: 1 })).toBeVisible();
    await expect(page.locator('.itinerary')).toContainText(
      /Booking reference|Your itinerary is ready once your booking is confirmed/,
    );
    await expectTripDocumentDownload(page); // the voucher, from the itinerary page (ADR 0053)
    await expectFitsEveryWidth(page);
    await page.goto('/trips');
    await expect(page.locator('li.trip')).toHaveCount(1);
    // CUS-17: the trip shows its product as text for screen readers.
    await expect(page.locator('li.trip .trip-product')).toHaveText('Hotel');
    await expectFitsEveryWidth(page);
    expect(errors).toEqual([]);
  });
});
