import { expect } from '@playwright/test';
import { test } from '../../support/test';
import { routeApiToBackend } from '../../support/api';
import {
  collectPageErrors,
  expectFitsEveryWidth,
} from '../../support/page-checks';

// CUS-25: the public pages for the suggested routes, and what search engines are told. This build and server have no
// public origin (PUBLIC_ORIGIN), like every environment but production.
test.describe('route landing pages', () => {
  test('a route page is prerendered with its heading, description and filled-in search', async ({
    request,
  }) => {
    const response = await request.get('/flights/tunis-to-paris');
    expect(response.status()).toBe(200);
    const html = await response.text(); // no JavaScript ran
    expect(html).toContain('Flights from Tunis (TUN) to Paris (CDG)</h1>');
    expect(html).toContain(
      '<title>Flights from Tunis (TUN) to Paris (CDG) | Ahlan Trips</title>',
    );
    expect(html).toMatch(
      /<meta name="description" content="Search flights from Tunis/,
    );
    expect(html).not.toContain('rel="canonical"');
  });

  test('a visitor opens a route from the home page and only has to choose the dates', async ({
    page,
  }) => {
    const errors = collectPageErrors(page);
    await routeApiToBackend(page);
    await page.goto('/');
    await page.getByRole('link', { name: 'Tunis to Istanbul' }).click();
    await expect(page).toHaveURL(/\/flights\/tunis-to-istanbul$/);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(
      'Flights from Tunis (TUN) to Istanbul (IST)',
    );
    await expect(page.locator('#origin')).toHaveValue('TUN');
    await expect(page.locator('#destination')).toHaveValue('IST');
    await expect(page.locator('#departureDate')).toBeFocused();
    await expectFitsEveryWidth(page);

    await page
      .locator('app-landing-intro')
      .getByRole('link', { name: 'Tunis to Rome' })
      .click();
    await expect(page.locator('#destination')).toHaveValue('FCO');
    expect(errors).toEqual([]);
  });

  test('F-144: an unknown route is a real 404', async ({ request }) => {
    expect((await request.get('/flights/tunis-to-atlantis')).status()).toBe(
      404,
    );
  });

  test('F-145: without a public origin nothing is offered to search engines', async ({
    request,
  }) => {
    expect(await (await request.get('/robots.txt')).text()).toBe(
      'User-agent: *\nDisallow: /\n',
    );
    expect((await request.get('/sitemap.xml')).status()).toBe(404);
  });
});
