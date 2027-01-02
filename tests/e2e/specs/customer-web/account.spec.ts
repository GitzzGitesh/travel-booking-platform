import { randomUUID } from 'node:crypto';
import { expect } from '@playwright/test';
import { test } from '../../support/test';
import { fillBirthAndGender } from '../../support/traveller';
import {
  requireDatabase,
  routeApiToBackend,
  signInCustomerForDevelopment,
} from '../../support/api';
import {
  collectPageErrors,
  expectNoAccessibilityViolations,
} from '../../support/page-checks';

// The account page against the real Api (ADR 0051, C1): contact details with the +216 phone field, the marketing
// opt-in (off until ticked), and a saved traveller added, edited and deleted. Synthetic data only.
test.describe('customer account', () => {
  test.beforeEach(async ({ page }) => {
    test.slow();
    requireDatabase();
    await routeApiToBackend(page);
  });

  test('a signed-out visitor is asked to sign in', async ({ page }) => {
    await page.goto('/account');

    await expect(
      page.getByRole('heading', { name: 'My account' }),
    ).toBeVisible();
    await expect(
      page.getByText('Sign in to manage your details'),
    ).toBeVisible();
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute(
      'content',
      'noindex',
    );
  });

  test('a customer saves their details, opts in to emails and manages a saved traveller', async ({
    page,
  }) => {
    const errors = collectPageErrors(page);
    await page.goto('/');
    await signInCustomerForDevelopment(page, randomUUID());
    await page.goto('/account');
    await expect(
      page.getByRole('heading', { name: 'Your details' }),
    ).toBeVisible();
    await expectNoAccessibilityViolations(page);

    // Marketing is off by default.
    const optIn = page.locator(
      'app-marketing-preference input:not([disabled])',
    );
    await expect(optIn).not.toBeChecked();

    await page.getByLabel('Contact email').fill('ada.testperson@example.com');
    await expect(page.getByRole('button', { name: 'Country code: Tunisia +216' })).toBeVisible();
    await page.locator('#profile-phone').fill('20 123 456');
    await page.getByRole('button', { name: 'Save details' }).click();
    await expect(
      page.getByRole('status').filter({ hasText: 'Your details are saved.' }),
    ).toBeAttached();

    await optIn.check();
    await page.getByRole('button', { name: 'Save preferences' }).click();
    await expect(
      page.getByText('You agreed to offers by email on'),
    ).toBeVisible();

    await page.getByRole('button', { name: 'Add a traveller' }).click();
    const editor = page.getByRole('dialog', { name: 'Add a traveller' });
    await editor.getByLabel('Given names').fill('Grace');
    await editor.getByLabel('Surname').fill('Testperson');
    await fillBirthAndGender(page, '1988-03-02', 'Female');
    await editor.getByRole('checkbox').check();
    await expectNoAccessibilityViolations(page);
    await editor.getByRole('button', { name: 'Save traveller' }).click();
    await expect(page.locator('app-saved-travellers .list')).toContainText('Grace Testperson');

    await page.reload();
    await expect(page.locator('app-saved-travellers .list')).toContainText('Grace Testperson');
    await expect(page.locator('#profile-phone')).toHaveValue('20123456');
    await expect(optIn).toBeChecked();

    await page.getByRole('button', { name: 'Delete Grace' }).click();
    await page
      .getByRole('dialog', { name: 'Delete this traveller?' })
      .getByRole('button', { name: 'Delete' })
      .click();
    await expect(page.locator('app-saved-travellers .list')).toHaveCount(0);
    expect(errors).toEqual([]);
  });
});
