import { expect, test as base } from '@playwright/test';

/**
 * The `test` for customer-web journeys: the home page's intro (ADR 0055) counts as already seen in this browser session,
 * as for a returning visitor. The intro has its own tests (intro.spec.ts), which use Playwright's `test`.
 *
 * Every journey also fails if the browser refused anything under the site's security policy (F-159).
 */
export const test = base.extend({
  page: async ({ page }, use) => {
    await page.addInitScript(() => sessionStorage.setItem('ahlan.intro.v2', '1'));
    const refused: string[] = [];
    page.on('console', (message) => {
      if (message.text().includes('Content Security Policy')) refused.push(message.text());
    });
    await use(page);
    expect(refused).toEqual([]);
  },
});
