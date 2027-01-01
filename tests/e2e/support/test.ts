import { test as base } from '@playwright/test';

/**
 * The `test` for customer-web journeys: the home page's intro (ADR 0055) counts as already seen in this browser session,
 * as for a returning visitor. The intro has its own tests (intro.spec.ts), which use Playwright's `test`.
 */
export const test = base.extend({
  page: async ({ page }, use) => {
    await page.addInitScript(() => sessionStorage.setItem('ahlan.intro.v2', '1'));
    await use(page);
  },
});
