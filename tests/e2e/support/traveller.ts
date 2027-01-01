import type { Page } from '@playwright/test';

/** Types a date of birth (yyyy-MM-dd) as a person does, in its DD / MM / YYYY parts, and chooses the gender. */
export async function fillBirthAndGender(
  page: Page,
  birth: string,
  gender: 'Female' | 'Male',
): Promise<void> {
  const [year, month, day] = birth.split('-');
  await page.getByRole('group', { name: 'Date of birth' }).getByLabel('Day').click();
  await page.keyboard.type(`${day}${month}${year}`); // each part moves on to the next
  await page.getByRole('radio', { name: gender, exact: true }).check();
}

/** Gives a synthetic passport, which every flight traveller needs. */
export async function fillPassport(page: Page): Promise<void> {
  await page.getByLabel('Passport number').fill('x1234567'); // shown, and kept, in capitals
  await page.getByRole('group', { name: 'Passport expiry date' }).getByLabel('Day').click();
  await page.keyboard.type('31012035');
  await page.getByLabel('Nationality').selectOption('TN');
}
