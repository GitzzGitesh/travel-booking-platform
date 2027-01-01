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
