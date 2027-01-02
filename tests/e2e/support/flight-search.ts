import { expect, type Locator, type Page } from '@playwright/test';

/**
 * Moves the calendar's focused day with a key, and waits until it has moved. The calendar redraws when a picked date is in
 * another month, and a key pressed before the new day has focus is lost: the test would then search other dates.
 */
async function moveDay(page: Page, key: string): Promise<void> {
  const day = page.getByRole('dialog').locator('button.day:focus');
  const before = (await day.getAttribute('data-date'))!;
  await page.keyboard.press(key);
  await expect(day).toHaveAttribute('data-date', /./);
  await expect(day).not.toHaveAttribute('data-date', before);
}

/**
 * Fills the search with the keyboard-driven calendar: it opens on today, so 4 weeks and 2 days later is 30 days
 * ahead, and a round trip continues straight to the return date, one week after departure.
 */
export async function fillSearch(
  page: Page,
  options: {
    roundTrip?: boolean;
    cabin?: string;
    destination?: string;
    /** False when the test has already filled From and To itself (the airport combobox journeys). */
    airports?: boolean;
  } = {},
): Promise<void> {
  // The page is server-rendered: typing before Angular hydrates it is lost when hydration resets the form. Hydration
  // removes the server's `ngh` markers, so wait until none is left.
  await expect(page.locator('[ngh]')).toHaveCount(0, { timeout: 15_000 });
  if (options.roundTrip) {
    await page.getByLabel('Round trip').check();
  }
  if (options.airports !== false) {
    // Typed codes, as a customer may type them: the airport suggestions never have to be used (F-90).
    await page.getByLabel('From', { exact: true }).fill('lhr');
    await page.getByLabel('To', { exact: true }).fill(options.destination ?? 'jfk');
  }

  await page.getByRole('button', { name: /^Departure/ }).click();
  const calendar = page.getByRole('dialog', {
    name: /Choose your departure date/,
  });
  await expect(calendar).toBeVisible();
  // The dialog focuses its first control, then the calendar moves focus to today: wait for that.
  await expect(calendar.locator('button.day:focus')).toHaveAttribute('aria-current', 'date');
  for (const key of [
    'ArrowDown',
    'ArrowDown',
    'ArrowDown',
    'ArrowDown',
    'ArrowRight',
    'ArrowRight',
  ]) {
    await moveDay(page, key);
  }
  await page.keyboard.press('Enter');
  if (options.roundTrip) {
    await expect(page.getByRole('heading', { name: 'Choose your return date' })).toBeVisible();
    await moveDay(page, 'ArrowDown');
    await page.keyboard.press('Enter');
  }
  await expect(page.getByRole('dialog')).toHaveCount(0);

  if (options.cabin) {
    await page.getByRole('button', { name: /^Travellers/ }).click();
    await page.getByRole('dialog').getByLabel(options.cabin).check();
    await page.getByRole('button', { name: 'Done' }).click();
  }
}

export const results = (page: Page) => page.locator('.offers > li');

/** Chooses the fare already picked in "Choose your fare" (ADR 0056): the one whose price the result showed. */
export async function chooseFare(page: Page): Promise<void> {
  const fares = page.getByRole('dialog', { name: 'Choose your fare' });
  await fares.getByRole('button', { name: /^Continue/ }).click();
}

/** Selects a result, and its lowest fare. */
export async function selectFlight(page: Page, result: Locator): Promise<void> {
  await result.getByRole('button', { name: 'Select this flight' }).click();
  await chooseFare(page);
}

/** From the filled-in travellers of a flight, past the name check and the add-ons (optional), to the payment. */
export async function continueToPayment(
  page: Page,
  onAddOns?: () => Promise<void>,
): Promise<void> {
  await page.getByRole('button', { name: 'Continue', exact: true }).click();
  const names = page.getByRole('dialog', { name: 'Name exactly as on passport?' });
  await names.getByRole('button', { name: 'Confirm' }).click();
  await expect(page.getByRole('heading', { name: 'Add-ons' })).toBeFocused();
  await onAddOns?.();
  await page.getByRole('button', { name: 'Continue to payment' }).click();
}
