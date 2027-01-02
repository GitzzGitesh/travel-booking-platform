import { randomUUID } from 'node:crypto';
import { expect } from '@playwright/test';
import { test } from '../../support/test';
import {
  journeyTimeout,
  requireDatabase,
  routeApiToBackend,
  signInCustomerForDevelopment,
} from '../../support/api';
import { continueToPayment, fillSearch, results, selectFlight } from '../../support/flight-search';
import {
  collectPageErrors,
  expectFitsEveryWidth,
  expectNoAccessibilityViolations,
  expectTripDocumentDownload,
} from '../../support/page-checks';
import { fillBirthAndGender, fillPassport } from '../../support/traveller';

// The booking journey against the real Api and the deterministic mocks (ADR 0028, ADR 0006): a signed-in customer
// selects a flight, confirms its price, gives the travellers and pays with a test method; the airline confirms.
test.describe('customer booking', () => {
  test.beforeEach(async ({ page }) => {
    // Whole journeys: a search, a booking and accessibility scans, with each module's first database use.
    test.setTimeout(journeyTimeout);
    requireDatabase();
    await routeApiToBackend(page);
  });

  test('a signed-in customer books a flight end to end and sees the booking reference', async ({
    page,
    context,
  }) => {
    const errors = collectPageErrors(page);
    await page.goto('/');
    await signInCustomerForDevelopment(page, randomUUID());
    const session = (await context.cookies()).find((c) => c.name === '__Host-tb-customer');
    expect(session).toMatchObject({
      httpOnly: true,
      secure: true,
      sameSite: 'Lax',
    });
    await page.reload();
    // Signed in: the header shows the account menu, which holds "Sign out" (ADR 0052).
    await expect(page.getByRole('button', { name: 'Account', exact: true })).toBeVisible();

    await fillSearch(page);
    await page.getByRole('button', { name: 'Search flights' }).click();
    const saved = page.waitForResponse((r) => r.url().endsWith('/api/v1/flights/selected-offers'), {
      timeout: 30_000,
    });
    await selectFlight(page, results(page).first());
    await saved;
    await page.getByRole('button', { name: 'Confirm price' }).click();
    await expect(page.getByRole('dialog', { name: 'Your selection' })).toContainText('Price confirmed with the airline');

    await page.getByRole('button', { name: 'Continue to booking' }).click();
    await expect(page).toHaveURL(/\/booking\/[0-9a-f-]{36}$/);
    await expect(page.getByRole('heading', { name: 'Who is travelling' })).toBeVisible();
    // CUS-28: each stage fits 360, 768 and 1440 px with no horizontal scroll, and passes axe at each width.
    await expectFitsEveryWidth(page);

    await page.getByLabel('Given names').fill('Ada');
    await page.getByLabel('Surname').fill('Testperson');
    await fillBirthAndGender(page, '1990-05-17', 'Female');
    await fillPassport(page);
    await page.getByLabel('Email').fill('ada.testperson@example.com');
    // CUS-09: +216 stays preselected; only the national number is typed.
    await expect(page.getByRole('button', { name: 'Country code: Tunisia +216' })).toBeVisible();
    await page.locator('#contact-phone').fill('20 123 456');
    await continueToPayment(page, async () => {
      // ADR 0061: extras are priced by the server and shown apart from the total, which stays the flight's.
      const summary = page.locator('.fare-rail');
      const total = (await summary.locator('.sum').first().textContent())!;
      await page.getByRole('radio', { name: /^Seat 20A, / }).check();
      await expect(summary).toContainText(/1 seat.*Add-ons subtotal/s);
      for (const section of ['Meals', 'Extra baggage', 'Travel insurance']) {
        await page.getByRole('button', { name: new RegExp(`^${section}`) }).click();
      }
      await page.getByRole('button', { name: 'One more Fresh fruit plate' }).click();
      await page.getByRole('radio', { name: /^\+10 kg/ }).check();
      await page.getByRole('radio', { name: 'Yes, add insurance' }).check();
      await expect(summary).toContainText(/1 seat.*1 meal.*1 extra bag.*Travel insurance/s);
      await expect(summary.locator('.sum').first()).toHaveText(total);
      await expectFitsEveryWidth(page);
    });

    await expect(page.getByRole('heading', { name: 'Payment' })).toBeFocused();
    await expect(page.getByLabel('Test payment: approved')).toBeChecked();
    await expectFitsEveryWidth(page);
    await page.getByRole('button', { name: /^Pay / }).click();

    await expect(page.locator('.summary')).toContainText('Confirmed', {
      timeout: 30_000,
    });
    await expect(page.locator('.summary')).toContainText('Booking reference');
    // CUS-15: what happens next, for a confirmed flight.
    await expect(page.getByRole('heading', { name: 'What happens next' })).toBeVisible();
    await expect(page.locator('.next-steps')).toContainText('Check in with the airline');
    await expectFitsEveryWidth(page);

    // CUS-16 (ADR 0053): the PDF, and asking for it by email again.
    await expectTripDocumentDownload(page);
    await page.getByRole('button', { name: 'Email it to me again' }).click();
    await expect(page.getByText('We are emailing your travel documents')).toBeVisible();
    await expectNoAccessibilityViolations(page);

    // CUS-16: the printable itinerary of this booking. Tickets may still be on their way (ADR 0036), so
    // the page may still say the itinerary follows; either way it passes axe. Ticket numbers on the
    // booking page and the itinerary are covered by the unit specs and the API tests.
    const bookingUrl = page.url();
    await page.goto(`${bookingUrl}/itinerary`);
    await expect(page.getByRole('heading', { name: 'Itinerary', level: 1 })).toBeVisible();
    await expect(page.locator('.itinerary')).toContainText(
      /Booking reference|Your itinerary is ready once your booking is confirmed/,
    );
    await expectFitsEveryWidth(page);
    await page.goto(bookingUrl);
    await expect(page.locator('.summary')).toContainText('Confirmed', { timeout: 30_000 });

    // CUS-18: the indicative quote (or why there is none yet) is shown before asking to cancel, and never blocks it.
    await page.getByRole('button', { name: 'See what you would get back' }).click();
    await expect(page.locator('.quote')).toContainText(/estimate/);
    await expectNoAccessibilityViolations(page);

    // ADR 0029: asking to cancel records a request (nothing is cancelled), and the trip is listed.
    await page.getByRole('button', { name: 'Ask to cancel this booking' }).click();
    await expect(page.getByText('You asked to cancel this booking')).toBeVisible();
    await expect(page.locator('.summary')).toContainText('Confirmed');
    await expectNoAccessibilityViolations(page);
    await page
      .getByRole('navigation', { name: 'Main' })
      .getByRole('link', { name: 'My trips' })
      .click();
    await expect(page.getByRole('heading', { name: 'My trips' })).toBeVisible();
    await expect(page.locator('li.trip')).toHaveCount(1);
    // CUS-17: the trip shows its product as text for screen readers.
    await expect(page.locator('li.trip .trip-product')).toHaveText('Flight');
    await expectFitsEveryWidth(page);
    expect(errors).toEqual([]);
  });

  test('a declined test payment charges nothing and lets the customer try again', async ({
    page,
  }) => {
    await page.goto('/');
    await signInCustomerForDevelopment(page, randomUUID());
    await page.reload();
    await fillSearch(page);
    await page.getByRole('button', { name: 'Search flights' }).click();
    const saved = page.waitForResponse((r) => r.url().endsWith('/api/v1/flights/selected-offers'), {
      timeout: 30_000,
    });
    await selectFlight(page, results(page).first());
    await saved;
    await page.getByRole('button', { name: 'Confirm price' }).click();
    await page.getByRole('button', { name: 'Continue to booking' }).click();

    await page.getByLabel('Given names').fill('Alan');
    await page.getByLabel('Surname').fill('Testperson');
    await fillBirthAndGender(page, '1985-01-02', 'Male');
    await fillPassport(page);
    await page.getByLabel('Email').fill('alan.testperson@example.com');
    await page.locator('#contact-phone').fill('20 123 457');
    await continueToPayment(page);
    await page.getByLabel('Test payment: declined').check();
    await page.getByRole('button', { name: /^Pay / }).click();

    await expect(page.getByRole('alert')).toContainText('nothing was charged');
    await expect(page.locator('.summary')).toContainText('Waiting for your details and payment');
    await page.getByLabel('Test payment: approved').check();
    await page.getByRole('button', { name: /^Pay / }).click();
    await expect(page.locator('.summary')).toContainText('Confirmed', {
      timeout: 30_000,
    });
  });

  test('a signed-out visitor is asked to sign in before booking', async ({ page }) => {
    await page.goto(`/booking/${randomUUID()}`);
    await expect(page.getByText('Sign in to see and complete your booking.')).toBeVisible();
    await expectNoAccessibilityViolations(page);
  });
});
