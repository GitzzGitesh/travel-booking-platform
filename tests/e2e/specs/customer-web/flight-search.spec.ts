import { expect, type Page } from '@playwright/test';
import { test } from '../../support/test';
import { requireDatabase, routeApiToBackend } from '../../support/api';
import { chooseFare, fillSearch, results, selectFlight } from '../../support/flight-search';
import { collectPageErrors, expectNoAccessibilityViolations } from '../../support/page-checks';

// The customer flight search journey against the production build, the real Api, and the deterministic mock. A real
// search reads the pricing rules (ADR 0038), so those journeys need the database too (requireDatabase).

async function expectNoHorizontalOverflow(page: Page): Promise<void> {
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow).toBeLessThanOrEqual(0);
}

test.describe('customer flight search', () => {
  test('searches and shows priced offers', async ({ page }) => {
    requireDatabase();
    const errors = collectPageErrors(page);
    await routeApiToBackend(page);
    await page.goto('/');

    await fillSearch(page);
    await page.getByRole('button', { name: 'Search flights' }).click();

    const heading = page.getByRole('heading', { name: 'Available flights' });
    await expect(heading).toBeFocused();
    await expect(results(page)).toHaveCount(3);
    await expect(page.getByRole('status')).toHaveText('3 flights found.');
    await expect(page.locator('.search-summary')).toContainText('LHR → JFK');
    await expect(results(page).first()).toContainText('LHR');
    await expect(results(page).first()).toContainText('TND');
    await expect(results(page).first()).toContainText('Nonstop');

    await expectNoAccessibilityViolations(page);
    expect(errors).toEqual([]);
  });

  test('the calendar and traveller pickers are accessible dialogs', async ({ page }) => {
    await page.goto('/');

    await page.getByRole('button', { name: /^Departure/ }).click();
    await expect(page.getByRole('dialog', { name: /departure date/ })).toBeVisible();
    await expect(page.locator('dialog.calendar button.day:focus')).toHaveAttribute(
      'aria-current',
      'date',
    );
    await expectNoAccessibilityViolations(page);
    await page.keyboard.press('Escape');
    await expect(page.getByRole('button', { name: /^Departure/ })).toBeFocused();

    await page.getByRole('button', { name: /^Travellers/ }).click();
    const travellers = page.getByRole('dialog', { name: 'Travellers & cabin' });
    await travellers.getByRole('button', { name: 'Add one child' }).click();
    await expect(travellers.getByRole('group', { name: 'Children' })).toContainText('1');
    await expectNoAccessibilityViolations(page);
    await page.keyboard.press('Escape');
    await expect(page.getByRole('button', { name: /^Travellers/ })).toContainText('2 Travellers');
  });

  test('selects an offer, which the Api stores, and replays it idempotently', async ({ page }) => {
    requireDatabase();
    const errors = collectPageErrors(page);
    await routeApiToBackend(page);
    const selections: number[] = [];
    page.on('response', (response) => {
      if (response.url().endsWith('/api/v1/flights/selected-offers'))
        selections.push(response.status());
    });
    await page.goto('/');

    await fillSearch(page);
    await page.getByRole('button', { name: 'Search flights' }).click();
    await expect(results(page)).toHaveCount(3);

    // Wait for the Api's answer, not a fixed UI timeout: its first database use (connection and EF Core model
    // initialisation) can take longer under a parallel run.
    const saved = page.waitForResponse((r) => r.url().endsWith('/api/v1/flights/selected-offers'), {
      timeout: 30_000,
    });
    await selectFlight(page, results(page).nth(1));
    await saved;

    await expect(page.getByRole('heading', { name: 'Your selection' })).toBeFocused();
    const modal = page.getByRole('dialog', { name: 'Your selection' });
    await expect(modal).toContainText('LHR to JFK');
    await expect(modal).toContainText('Held until');
    expect(selections).toEqual([201]);
    await expectNoAccessibilityViolations(page);

    // Escape closes it: the flight stays selected, and focus goes back to its button.
    await page.keyboard.press('Escape');
    await expect(modal).toBeHidden();
    const selected = results(page).nth(1).getByRole('button', { name: 'Selected' });
    await expect(selected).toHaveAttribute('aria-pressed', 'true');
    await expect(selected).toBeFocused();

    // Selecting the same offer again returns the stored selection (200), not a second row.
    await selected.click();
    await chooseFare(page);
    await expect.poll(() => selections).toEqual([201, 200]);
    await expect(modal).toBeVisible();
    await modal.getByRole('button', { name: 'Change flight' }).click();
    await expect(modal).toBeHidden();

    await expectNoAccessibilityViolations(page);
    expect(errors).toEqual([]);
  });

  test('an expired offer asks the customer to search again', async ({ page }) => {
    requireDatabase();
    await routeApiToBackend(page);
    await page.route('**/api/v1/flights/selected-offers', (route) =>
      route.fulfill({
        status: 422,
        contentType: 'application/problem+json',
        json: {
          type: 'offer-expired',
          title: 'This offer is no longer available. Please search again.',
          status: 422,
        },
      }),
    );
    await page.goto('/');

    await fillSearch(page);
    await page.getByRole('button', { name: 'Search flights' }).click();
    await selectFlight(page, results(page).first());

    await expect(page.getByRole('heading', { name: 'Offer no longer available' })).toBeFocused();
    await expectNoAccessibilityViolations(page);

    await page.getByRole('button', { name: 'Search again' }).click();
    await expect(results(page)).toHaveCount(3);
    await expect(page.getByRole('heading', { name: 'Offer no longer available' })).toHaveCount(0);
  });

  test('round trip in business shows outbound and return legs', async ({ page }) => {
    requireDatabase();
    await routeApiToBackend(page);
    await page.goto('/');

    await fillSearch(page, { roundTrip: true, cabin: 'Business' });
    await expect(page.getByRole('button', { name: /^Travellers/ })).toContainText('Business');
    await page.getByRole('button', { name: 'Search flights' }).click();

    await expect(results(page)).toHaveCount(3);
    await expect(results(page).first().getByRole('heading', { name: 'Outbound' })).toBeVisible();
    await expect(results(page).first().getByRole('heading', { name: 'Return' })).toBeVisible();
    await expect(results(page).first()).toContainText('JFK');
    await expect(page.locator('.search-summary')).toContainText('Business');
  });

  test('sorts and filters the returned flights', async ({ page }) => {
    requireDatabase();
    await routeApiToBackend(page);
    await page.goto('/');
    await fillSearch(page);
    await page.getByRole('button', { name: 'Search flights' }).click();
    await expect(results(page)).toHaveCount(3);

    await page.getByLabel('Earliest', { exact: true }).check();
    const firstTime = await results(page).first().locator('.time').first().textContent();
    const lastTime = await results(page).last().locator('.time').first().textContent();
    expect(firstTime!.trim() <= lastTime!.trim()).toBe(true);

    const sidebar = page.getByRole('complementary', { name: 'Filter flights' });
    await sidebar.getByLabel(/^Morning/).check();
    await expect(results(page)).toHaveCount(1);
    await expect(page.getByRole('list', { name: 'Active filters' })).toContainText('Morning');
    await expectNoAccessibilityViolations(page);

    await page.getByRole('button', { name: 'Remove filter: Morning' }).click();
    await expect(results(page)).toHaveCount(3);
  });

  test('compares the fares of a flight, and keeps the one chosen', async ({ page }) => {
    requireDatabase();
    const errors = collectPageErrors(page);
    await routeApiToBackend(page);
    await page.goto('/');
    await fillSearch(page);
    await page.getByRole('button', { name: 'Search flights' }).click();
    await expect(results(page)).toHaveCount(3);

    // ADR 0056: the prices of nearby dates, and only fares that give money back once asked for.
    const dates = page.getByRole('region', { name: 'Prices on nearby dates' });
    await expect(dates.getByRole('button')).toHaveCount(7);
    await expect(dates.locator('[aria-current="date"]')).toHaveCount(1);

    await results(page).first().getByRole('button', { name: 'Select this flight' }).click();
    const fares = page.getByRole('dialog', { name: 'Choose your fare' });
    await expect(fares.getByRole('radio')).toHaveCount(3);
    await expect(fares.getByRole('radio').first()).toBeChecked();
    await expect(fares).toContainText('Recommended');
    await expectNoAccessibilityViolations(page);
    await fares.getByRole('radio').first().press('ArrowRight');
    await expect(fares.getByRole('radio', { name: /^Flexi/ })).toBeChecked();
    const price = await fares.locator('.sum strong').textContent();
    await fares.getByRole('button', { name: /^Continue/ }).click();
    await expect(page.getByRole('heading', { name: 'Your selection' })).toBeFocused({
      timeout: 30_000,
    });
    await expect(page.locator('.sel-price')).toContainText(price!);
    await page.keyboard.press('Escape');

    await dates.getByRole('button').nth(4).click();
    await expect(dates.getByRole('button').nth(3)).toHaveAttribute('aria-current', 'date');
    await expect(results(page)).toHaveCount(3);
    expect(errors).toEqual([]);
  });

  for (const width of [360, 390]) {
    test(`works at ${width}px: no horizontal scrolling, filter sheet, selection`, async ({
      page,
    }) => {
      requireDatabase();
      await page.setViewportSize({ width, height: 800 });
      await routeApiToBackend(page);
      await page.route('**/api/v1/flights/selected-offers', (route) =>
        route.fulfill({ status: 500, json: { status: 500 } }),
      );
      await page.goto('/');
      await expectNoHorizontalOverflow(page);

      await fillSearch(page, { roundTrip: true });
      await page.getByRole('button', { name: 'Search flights' }).click();
      await expect(results(page)).toHaveCount(3);
      await expectNoHorizontalOverflow(page);
      await expectNoAccessibilityViolations(page);

      await expect(page.getByRole('complementary', { name: 'Filter flights' })).toBeHidden();
      await page.getByRole('button', { name: /^Filters/ }).click();
      const sheet = page.getByRole('dialog', { name: 'Filters' });
      await sheet.getByLabel(/^Afternoon/).check();
      await expectNoAccessibilityViolations(page);
      await sheet.getByRole('button', { name: 'Show 1 flight' }).click();
      await expect(results(page)).toHaveCount(1);
      await expect(page.getByRole('button', { name: /^Filters/ })).toContainText('1');

      await selectFlight(page, results(page).first());
      await expect(page.getByRole('heading', { name: 'Selection not saved' })).toBeFocused();
      await expectNoHorizontalOverflow(page);
    });
  }

  test('tablet layout keeps the search usable and opens the menu', async ({ page }) => {
    requireDatabase();
    await page.setViewportSize({ width: 768, height: 1024 });
    await routeApiToBackend(page);
    await page.goto('/');

    await page.getByRole('button', { name: 'Menu' }).click();
    const menu = page.getByRole('dialog', { name: 'Menu' });
    await expect(menu.getByRole('link', { name: 'Flights' })).toHaveAttribute(
      'aria-current',
      'page',
    );
    await expectNoAccessibilityViolations(page);
    await page.keyboard.press('Escape');
    await expect(page.getByRole('button', { name: 'Menu' })).toHaveAttribute(
      'aria-expanded',
      'false',
    );

    await fillSearch(page);
    await page.getByRole('button', { name: 'Search flights' }).click();
    await expect(results(page)).toHaveCount(3);
    await expectNoHorizontalOverflow(page);
  });

  test.describe('airport lookup (CUS-03)', () => {
    const waitForHydration = (page: Page) =>
      expect(page.locator('[ngh]')).toHaveCount(0, { timeout: 15_000 });

    test('Type_Tunis_choose_TUN_by_keyboard_and_search', async ({ page }) => {
      requireDatabase();
      const errors = collectPageErrors(page);
      await routeApiToBackend(page);
      await page.goto('/');
      await waitForHydration(page);

      const from = page.getByRole('combobox', { name: 'From', exact: true });
      await from.fill('Tunis');
      const list = page.getByRole('listbox', { name: 'From suggestions' });
      await expect(list).toBeVisible();
      await expect(from).toHaveAttribute('aria-expanded', 'true');
      await expect(
        list.getByRole('option', {
          name: 'Tunis-Carthage International Airport Tunis, Tunisia TUN',
        }),
      ).toBeVisible();
      await expectNoAccessibilityViolations(page);

      await page.keyboard.press('ArrowDown');
      await expect(from).toHaveAttribute('aria-activedescendant', 'origin-option-0');
      await page.keyboard.press('Enter');
      await expect(from).toHaveValue('TUN');
      await expect(list).toBeHidden();
      await expect(page.locator('#origin-hint')).toContainText('Tunis-Carthage');

      // A typed code and Tab: the code is kept as it is, upper-cased.
      const to = page.getByRole('combobox', { name: 'To', exact: true });
      await to.fill('cdg');
      await page.keyboard.press('Tab');
      await expect(to).toHaveValue('CDG');

      await fillSearch(page, { airports: false });
      await page.getByRole('button', { name: 'Search flights' }).click();
      await expect(results(page)).toHaveCount(3);
      await expect(page.locator('.search-summary')).toContainText('TUN → CDG');
      await expectNoAccessibilityViolations(page);
      expect(errors).toEqual([]);
    });

    test('F-90 Manual_IATA_entry_still_searches when the lookup is rate-limited', async ({
      page,
    }) => {
      requireDatabase();
      await routeApiToBackend(page);
      // Registered last, so it wins over the forwarding route: every lookup is refused (429).
      await page.route('**/api/v1/flights/airports**', (route) =>
        route.fulfill({
          status: 429,
          contentType: 'application/problem+json',
          json: {
            type: 'rate-limited',
            title: 'Too many requests.',
            status: 429,
          },
        }),
      );
      await page.goto('/');
      await waitForHydration(page);

      const from = page.getByRole('combobox', { name: 'From', exact: true });
      await from.fill('Lond');
      await expect(
        page.getByText('Suggestions are unavailable. Enter a three-letter airport code.'),
      ).toBeAttached();
      await expect(page.getByRole('listbox', { name: 'From suggestions' })).toBeHidden();
      await expect(from).toBeEnabled();

      await fillSearch(page);
      await page.getByRole('button', { name: 'Search flights' }).click();
      await expect(results(page)).toHaveCount(3);
      await expect(page.locator('.search-summary')).toContainText('LHR → JFK');
      await expectNoAccessibilityViolations(page);
    });

    test('Filters_by_max_price_and_shows_airline_code_fallback', async ({ page }) => {
      requireDatabase();
      await routeApiToBackend(page);
      await page.goto('/');
      await fillSearch(page);
      await page.getByRole('button', { name: 'Search flights' }).click();
      await expect(results(page)).toHaveCount(3);

      // The mock's synthetic carrier (ZZ) is in no airline list: it shows its code, never a made-up name.
      await expect(results(page).first().locator('.carrier-code').first()).toHaveText('ZZ');
      await expect(results(page).first().locator('.carrier-name').first()).toHaveText('ZZ');
      const sidebar = page.getByRole('complementary', {
        name: 'Filter flights',
      });
      await expect(sidebar.getByLabel(/^ZZ/)).toBeVisible();

      const maxPrice = sidebar.getByLabel('Maximum price');
      await expect(maxPrice).toHaveAttribute('aria-valuetext', 'Any price');
      await maxPrice.focus();
      await page.keyboard.press('Home');
      await expect(results(page)).toHaveCount(1);
      await expect(maxPrice).toHaveAttribute('aria-valuetext', /^Up to TND/);
      await expect(page.getByRole('list', { name: 'Active filters' })).toContainText('Up to TND');
      await expectNoAccessibilityViolations(page);

      await page.getByRole('button', { name: /^Remove filter: Up to/ }).click();
      await expect(results(page)).toHaveCount(3);

      // Every flight also sells a fare with a checked bag (ADR 0056): asked for, that fare and its price are shown.
      await expect(results(page).first()).toContainText('Saver fare');
      await sidebar.getByLabel(/^Checked bag included/).check();
      await expect(results(page)).toHaveCount(3);
      await expect(results(page).first()).toContainText('Flexi fare');
    });
  });

  test('invalid input is explained on the page without calling the API', async ({ page }) => {
    let apiCalls = 0;
    await page.route('**/api/**', (route) => {
      apiCalls++;
      return route.abort();
    });
    await page.goto('/');

    await page.getByRole('button', { name: 'Search flights' }).click();

    await expect(page.getByLabel('From', { exact: true })).toHaveAttribute('aria-invalid', 'true');
    await expect(page.getByLabel('From', { exact: true })).toBeFocused();
    await expect(page.getByText('Choose a departure date.')).toBeVisible();
    expect(apiCalls).toBe(0);
    await expectNoAccessibilityViolations(page);
  });

  test('no availability shows an empty state', async ({ page }) => {
    await page.route('**/api/v1/flights/searches', (route) =>
      route.fulfill({ json: { offers: [] } }),
    );
    await page.goto('/');

    await fillSearch(page);
    await page.getByRole('button', { name: 'Search flights' }).click();

    await expect(page.getByRole('heading', { name: 'No flights found' })).toBeFocused();
    await expect(page.getByText('No flights match this search.')).toBeVisible();
    await expectNoAccessibilityViolations(page);

    await page.getByRole('button', { name: 'Change search' }).click();
    await expect(page.getByLabel('From', { exact: true })).toBeFocused();
  });

  test('a supplier outage is explained without technical detail', async ({ page }) => {
    await page.route('**/api/v1/flights/searches', (route) =>
      route.fulfill({
        status: 503,
        contentType: 'application/problem+json',
        json: {
          type: 'provider-unavailable',
          title: 'Flight search is temporarily unavailable.',
          status: 503,
        },
      }),
    );
    await page.goto('/');

    await fillSearch(page);
    await page.getByRole('button', { name: 'Search flights' }).click();

    await expect(page.getByRole('alert')).toContainText('temporarily unavailable');
    await expect(page.getByRole('button', { name: 'Try again' })).toBeVisible();
    await expectNoAccessibilityViolations(page);
  });

  test.describe('price check before booking (revalidation)', () => {
    // The mock picks the revalidation outcome by destination: ZPC price changed (F-01), ZEX expired (F-02),
    // ZSO sold out (F-03); any other destination keeps its price.
    async function selectAndCheck(page: Page, destination: string): Promise<void> {
      requireDatabase();
      await routeApiToBackend(page);
      await page.goto('/');
      await fillSearch(page, { destination });
      await page.getByRole('button', { name: 'Search flights' }).click();
      const saved = page.waitForResponse(
        (r) => r.url().endsWith('/api/v1/flights/selected-offers'),
        {
          timeout: 30_000,
        },
      );
      await selectFlight(page, results(page).first());
      await saved;
      await expect(page.getByRole('heading', { name: 'Your selection' })).toBeFocused();
      await page.getByRole('button', { name: 'Confirm price' }).click();
    }

    test('an unchanged price is confirmed with the airline', async ({ page }) => {
      await selectAndCheck(page, 'jfk');

      await expect(page.getByRole('dialog', { name: 'Your selection' })).toContainText(
        'Price confirmed with the airline',
      );
      await expectNoAccessibilityViolations(page);
    });

    test('F-01 a changed price is shown and applied only after the customer accepts it', async ({
      page,
    }) => {
      await selectAndCheck(page, 'zpc');

      const change = page.getByRole('alert').filter({ hasText: 'The price has changed' });
      await expect(change.getByRole('heading', { name: 'The price has changed' })).toBeFocused();
      const previous = (await change.locator('s').textContent())!;
      const next = (await change.locator('strong').textContent())!;
      expect(next).not.toBe(previous);
      await expect(page.locator('.sel-price')).toContainText(previous);
      await expectNoAccessibilityViolations(page);

      await change.getByRole('button', { name: 'Accept new price' }).click();

      await expect(page.getByRole('dialog', { name: 'Your selection' })).toContainText(
        'Price confirmed with the airline',
      );
      await expect(page.locator('.sel-price')).toContainText(next);
    });

    test('F-02 an expired offer asks the customer to search again', async ({ page }) => {
      await selectAndCheck(page, 'zex');

      await expect(page.getByRole('heading', { name: 'Offer no longer available' })).toBeFocused();
      await page.getByRole('button', { name: 'Search again' }).click();
      await expect(results(page)).toHaveCount(3);
    });

    test('F-03 a sold-out offer asks the customer to search again', async ({ page }) => {
      await selectAndCheck(page, 'zso');

      await expect(page.getByRole('heading', { name: 'This flight is sold out' })).toBeFocused();
      await expectNoAccessibilityViolations(page);
      await page.getByRole('button', { name: 'Search again' }).click();
      await expect(results(page)).toHaveCount(3);
    });
  });
});
