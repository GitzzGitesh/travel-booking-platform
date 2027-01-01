import { readFile } from 'node:fs/promises';
import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';

// WCAG 2.2 AA, including the 2.0 and 2.1 A/AA rules it builds on (frontend rules: WCAG 2.2 AA).
const wcag22AaTags = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'];

/** Fails on any axe WCAG 2.2 AA violation, listing the rule, impact, and affected nodes. */
export async function expectNoAccessibilityViolations(page: Page): Promise<void> {
  // Let finite transitions and animations (a popover fading in, a card rising) end first: mid-fade, text is
  // momentarily translucent and axe would report its contrast. Endless ones (the loading shimmer) are left running.
  await page.evaluate(() =>
    Promise.all(
      document
        .getAnimations()
        .filter((animation) => animation.effect?.getComputedTiming().iterations !== Infinity)
        .map((animation) => animation.finished.catch(() => undefined)),
    ),
  );
  // Always from the top: a click that Playwright retries can leave the page scrolled anywhere, and where the sticky
  // header then half-covers a link, axe measures only the part still showing (target-size).
  await page.evaluate(() => window.scrollTo({ top: 0, behavior: 'instant' }));
  const results = await new AxeBuilder({ page }).withTags(wcag22AaTags).analyze();
  const violations = results.violations.map(
    (v) =>
      `${v.id} (${v.impact}): ${v.help} -> ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`,
  );
  expect(violations).toEqual([]);
}

/** Collects console errors and uncaught page errors for the lifetime of the page. */
export function collectPageErrors(page: Page): string[] {
  const errors: string[] = [];
  page.on('console', (message) => {
    if (message.type() === 'error') errors.push(`console: ${message.text()}`);
  });
  page.on('pageerror', (error) => errors.push(`pageerror: ${error.message}`));
  return errors;
}

/** The shell contract shared by both apps: skip link first in tab order, a header home link, and the main landmark. */
export async function expectShellLandmarks(page: Page, brand: string): Promise<void> {
  await expect(page.getByRole('banner').getByRole('link', { name: brand })).toHaveAttribute(
    'href',
    '/',
  );
  await expect(page.getByRole('main')).toBeAttached();

  await page.keyboard.press('Tab');
  const skipLink = page.getByRole('link', { name: 'Skip to main content' });
  await expect(skipLink).toBeFocused();
  await expect(skipLink).toBeInViewport();
  await page.keyboard.press('Enter');
  await expect(page.locator('main#main-content')).toBeFocused();
}

/** The widths every customer page must fit (CUS-28): a small phone, a tablet and a desktop. */
export const responsiveWidths = [360, 768, 1440] as const;

/**
 * Fails when the page scrolls sideways at the current width, naming the elements that stick out past the viewport
 * (CUS-28). Polled, so a layout that settles after a resize is not reported mid-reflow.
 */
export async function expectNoHorizontalScroll(page: Page): Promise<void> {
  await expect
    .poll(() =>
      page.evaluate(() => {
        const root = document.documentElement;
        if (root.scrollWidth <= root.clientWidth) return [];
        const describe = (element: Element) =>
          element.tagName.toLowerCase() +
          (element.id ? `#${element.id}` : '') +
          [...element.classList].map((name) => `.${name}`).join('');
        return [...document.body.querySelectorAll('*')]
          .filter((element) => element.getBoundingClientRect().right > root.clientWidth + 0.5)
          .slice(0, 10)
          .map(describe)
          .concat(`scrollWidth ${root.scrollWidth} > clientWidth ${root.clientWidth}`);
      }),
    )
    .toEqual([]);
}

/**
 * Checks the page as it stands at 360, 768 and 1440 px: no horizontal scroll and no axe violation at each width, then
 * puts the original viewport back so the journey carries on as before.
 */
export async function expectFitsEveryWidth(page: Page): Promise<void> {
  const original = page.viewportSize();
  for (const width of responsiveWidths) {
    await page.setViewportSize({ width, height: 900 });
    await expectNoHorizontalScroll(page);
    await expectNoAccessibilityViolations(page);
  }
  if (original) await page.setViewportSize(original);
}

/**
 * CUS-16 (ADR 0053): downloads the travel documents from the page's own button and checks it is a PDF, under a file name
 * that carries nothing personal. The journeys use synthetic travellers only.
 */
export async function expectTripDocumentDownload(page: Page): Promise<void> {
  const downloading = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Download PDF' }).click();
  const download = await downloading;
  expect(download.suggestedFilename()).toMatch(/^ahlan-trips-[0-9a-f]{8}\.pdf$/);
  const file = test.info().outputPath(download.suggestedFilename());
  await download.saveAs(file);
  expect((await readFile(file)).subarray(0, 5).toString()).toBe('%PDF-');
}
