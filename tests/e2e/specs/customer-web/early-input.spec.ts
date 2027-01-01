import { expect, type Page } from '@playwright/test';
import { test } from '../../support/test';

// A slow phone: the server's HTML is on screen before the page's JavaScript runs. What is typed and clicked meanwhile
// must not be lost, and the browser must not submit the form itself (that reloads the page).

/** Opens the page with its scripts held back; the returned function lets them run. */
async function openBeforeInteractive(page: Page, path: string): Promise<() => void> {
  let release = () => {};
  const released = new Promise<void>((resolve) => (release = resolve));
  await page.route('**/*.js', async (route) => {
    await released;
    await route.continue();
  });
  await page.goto(path, { waitUntil: 'commit' });
  return release;
}

test.describe('input before the page is interactive', () => {
  test('a typed hotel destination is kept, and the click searches once the page is ready', async ({
    page,
  }) => {
    const release = await openBeforeInteractive(page, '/hotels');
    await page.getByLabel('Destination').fill('PAR');
    await page.getByRole('button', { name: 'Search hotels' }).click();
    release();

    // The search ran: the missing dates are asked for, the destination is not.
    await expect(page.getByText(/^Choose (a|your) check-in/).last()).toBeVisible();
    await expect(page.getByLabel('Destination')).toHaveValue('PAR');
    await expect(page.getByLabel('Destination')).toHaveAttribute('aria-invalid', 'false');
    await expect(page).toHaveURL(/\/hotels$/); // never submitted by the browser
  });

  test('a typed airport is kept, and the click searches once the page is ready', async ({
    page,
  }) => {
    await page.route('**/api/**', (route) => route.abort());
    const release = await openBeforeInteractive(page, '/');
    await page.getByLabel('From', { exact: true }).fill('TUN');
    await page.getByRole('button', { name: 'Search flights' }).click();
    release();

    await expect(page.getByText('Choose a departure date.')).toBeVisible();
    await expect(page.getByLabel('From', { exact: true })).toHaveValue('TUN');
    await expect(page.getByLabel('To', { exact: true })).toHaveAttribute('aria-invalid', 'true');
    await expect(page).toHaveURL(/\/$/);
  });
});
