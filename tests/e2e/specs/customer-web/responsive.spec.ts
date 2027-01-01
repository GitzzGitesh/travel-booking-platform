import { expect, type Page } from '@playwright/test';
import { test } from '../../support/test';
import { routeApiToBackend } from '../../support/api';
import {
  expectNoAccessibilityViolations,
  expectNoHorizontalScroll,
  responsiveWidths,
} from '../../support/page-checks';

// CUS-28: every customer page that needs no database fits a small phone, a tablet and a desktop with no horizontal
// scroll, and passes axe at each width. The signed-in pages and the booking stages are checked in the booking
// journeys (booking.spec.ts, hotel-booking.spec.ts), which need the database.
const pages: readonly { name: string; path: string; ready: (page: Page) => Promise<void> }[] = [
  {
    name: 'home',
    path: '/',
    ready: (page) => expect(page.getByRole('button', { name: 'Search flights' })).toBeVisible(),
  },
  {
    name: 'route page',
    path: '/flights/tunis-to-paris',
    ready: (page) => expect(page.getByRole('heading', { name: 'Tunis to Paris' })).toBeVisible(),
  },
  {
    name: 'hotel search',
    path: '/hotels',
    ready: (page) => expect(page.getByRole('button', { name: 'Search hotels' })).toBeVisible(),
  },
  {
    name: 'My trips, signed out',
    path: '/trips',
    ready: (page) => expect(page.getByText('Sign in to see your trips.')).toBeVisible(),
  },
  {
    name: 'help',
    path: '/help',
    ready: (page) => expect(page.getByRole('heading', { level: 1 })).toBeVisible(),
  },
  {
    name: 'a legal page',
    path: '/legal/terms',
    ready: (page) => expect(page.getByRole('heading', { level: 1 })).toBeVisible(),
  },
  {
    name: 'account, signed out',
    path: '/account',
    ready: (page) => expect(page.getByText('Sign in to manage your details')).toBeVisible(),
  },
  {
    name: 'sign-in, signed out',
    path: '/sign-in',
    ready: (page) => expect(page.getByRole('heading', { level: 1 })).toHaveText('Welcome back'),
  },
  {
    name: 'not found',
    path: '/no-such-page',
    ready: (page) =>
      expect(page.getByRole('heading', { level: 1 })).toHaveText("We can't find that page"),
  },
];

test.describe('customer-web responsive layout', () => {
  test.beforeEach(async ({ page }) => {
    await routeApiToBackend(page);
  });

  for (const width of responsiveWidths) {
    for (const { name, path, ready } of pages) {
      test(`${name} fits ${width} px with no horizontal scroll and no axe violation`, async ({
        page,
      }) => {
        await page.setViewportSize({ width, height: 900 });

        await page.goto(path);
        await ready(page);

        await expectNoHorizontalScroll(page);
        await expectNoAccessibilityViolations(page);
      });
    }
  }
});
