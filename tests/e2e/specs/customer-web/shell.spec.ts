import { expect } from '@playwright/test';
import { test } from '../../support/test';
import {
  collectPageErrors,
  expectNoAccessibilityViolations,
  expectShellLandmarks,
} from '../../support/page-checks';

test.describe('customer-web shell', () => {
  test('home page is server-rendered with the shell landmarks', async ({ page }) => {
    const errors = collectPageErrors(page);

    const response = await page.goto('/');

    expect(response?.status()).toBe(200);
    await expect(page).toHaveTitle(/Ahlan Trips/);
    await expectShellLandmarks(page, 'Ahlan Trips');
    expect(errors).toEqual([]);
  });

  test('home page has no WCAG 2.2 AA violations', async ({ page }) => {
    await page.goto('/');

    await expectNoAccessibilityViolations(page);
  });

  test('Unknown_url_is_404_and_branded', async ({ page }) => {
    const response = await page.goto('/no-such-page');

    expect(response?.status()).toBe(404);
    expect(response?.headers()['cache-control']).toBe('no-store');
    await expect(page).toHaveTitle('Page not found | Ahlan Trips');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText("We can't find that page");
    await expect(page.getByRole('main')).not.toContainText('no-such-page');
    // Accessible names: each link's decorative chevron is aria-hidden.
    const next = page.getByRole('navigation', { name: 'Where to go next' }).getByRole('link');
    await expect(next).toHaveCount(4);
    for (const [index, name] of [
      'Search flights',
      'Search hotels',
      'Manage your bookings',
      'Help and support',
    ].entries()) {
      await expect(next.nth(index)).toHaveAccessibleName(name);
    }
    // An unknown legal slug is not found too; the signed-in pages stay the client shell.
    expect((await page.request.get('/legal/unknown')).status()).toBe(404);
    expect((await page.request.get('/trips')).status()).toBe(200);
    expect((await page.request.get('/booking/x')).status()).toBe(200);
    await expectNoAccessibilityViolations(page);
  });

  test('F91 Error_page_static_is_branded_and_accessible', async ({ page }) => {
    const errors = collectPageErrors(page);

    const response = await page.goto('/errors/500.html');

    expect(response?.status()).toBe(200);
    expect(response?.headers()['cache-control']).toBe('no-store');
    await expect(page).toHaveTitle('Something went wrong | Ahlan Trips');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(
      'Something went wrong on our side',
    );
    await expect(page.getByRole('img', { name: 'Ahlan Trips' })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Go to the home page' })).toHaveAttribute(
      'href',
      '/',
    );
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute('content', 'noindex');
    expect(await page.locator('script').count()).toBe(0);
    expect(errors).toEqual([]);
    await expectNoAccessibilityViolations(page);
  });

  test('Help_page_from_footer', async ({ page }) => {
    await page.goto('/');

    await page.getByRole('contentinfo').getByRole('link', { name: 'Help', exact: true }).click();

    await expect(page).toHaveURL(/\/help$/);
    await expect(page).toHaveTitle('Help and support | Ahlan Trips');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Help and support');
    await expect(
      page.getByRole('main').getByRole('link', { name: 'info@ahlan-trips.com' }),
    ).toBeVisible();
    expect((await page.request.get('/help')).status()).toBe(200);
    await expectNoAccessibilityViolations(page);
  });

  test('Each_legal_page_from_footer_shows_draft_notice', async ({ page }) => {
    const pages = [
      { link: 'Terms of sale', path: '/legal/terms', heading: 'Terms of sale' },
      { link: 'Privacy', path: '/legal/privacy', heading: 'Privacy notice' },
      { link: 'Cookies', path: '/legal/cookies', heading: 'Cookie policy' },
      { link: 'Legal notice', path: '/legal/notice', heading: 'Legal notice' },
    ];
    await page.goto('/');

    for (const legal of pages) {
      await page
        .getByRole('contentinfo')
        .getByRole('link', { name: legal.link, exact: true })
        .click();

      await expect(page).toHaveURL(new RegExp(legal.path + '$'));
      await expect(page.getByRole('heading', { level: 1 })).toHaveText(legal.heading);
      await expect(page.getByRole('main')).toContainText('Draft awaiting counsel.');
      await expect(page.locator('meta[name="robots"]')).toHaveAttribute('content', 'noindex');
      await expectNoAccessibilityViolations(page);
    }

    // Prerendered: the server sends each page as built, with the draft notice and noindex.
    for (const legal of pages) {
      const response = await page.request.get(legal.path);
      expect(response.status()).toBe(200);
      const html = await response.text();
      expect(html).toContain('Draft awaiting counsel.');
      expect(html).toContain('<meta name="robots" content="noindex">');
    }
  });
});

// Smooth scrolling (ADR 0055) learns the page's new length a moment late. A press just after the page grew (add-ons or
// results arriving, a section opened) must not move the page: the click would land elsewhere and do nothing.
test('a press just after the page grew leaves the page where it is', async ({ page }) => {
  await page.goto('/help');
  await expect(page.locator('html.lenis')).toBeAttached();

  const [before, after] = await page.evaluate(async () => {
    const added = document.createElement('div');
    added.style.height = '4000px';
    document.body.append(added);
    window.scrollTo({ top: document.documentElement.scrollHeight, behavior: 'instant' });
    const from = window.scrollY;
    added.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true }));
    await new Promise((resolve) => requestAnimationFrame(resolve));
    return [from, window.scrollY];
  });

  expect(before).toBeGreaterThan(3000);
  expect(after).toBe(before);
});
