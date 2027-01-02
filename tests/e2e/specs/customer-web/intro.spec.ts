import { expect, test, type Page } from '@playwright/test';
import { collectPageErrors, expectNoAccessibilityViolations } from '../../support/page-checks';

/** The home page's intro (ADR 0055). Playwright's own `test`: here the browser session is new. */
const intro = (page: Page) => page.locator('app-cinematic-intro');
const phase = (page: Page) =>
  page.evaluate(() => document.documentElement.getAttribute('data-intro'));

async function expectPageAsUsual(page: Page): Promise<void> {
  await expect(intro(page)).toHaveCount(0, { timeout: 10_000 }); // it may play its full 5.5s first
  for (const part of ['.site-header', '.product-tabs', '.search.card', '.suggestions']) {
    await expect(page.locator(part).first()).toHaveCSS('opacity', '1');
    await expect(page.locator(part).first()).toHaveCSS('transform', 'none');
  }
}

test.describe('home page intro', () => {
  test('plays once per browser session and leaves the page as it was', async ({ page }) => {
    const errors = collectPageErrors(page);
    await page.goto('/');
    expect(await phase(page)).toBe('on');

    await expectPageAsUsual(page);
    await page.getByLabel('Round trip').check();
    await expectNoAccessibilityViolations(page);

    await page.reload();
    expect(await phase(page)).toBeNull();
    await expectPageAsUsual(page);
    expect(errors).toEqual([]);
  });

  for (const [how, skip] of [
    ['a click', (page: Page) => page.mouse.click(300, 300)],
    ['a key', (page: Page) => page.keyboard.press('Escape')],
    ['the wheel', (page: Page) => page.mouse.wheel(0, 120)],
  ] as const) {
    test(`${how} skips it at once`, async ({ page }) => {
      await page.goto('/');
      expect(await phase(page)).toBe('on');

      await skip(page);

      await expect.poll(() => phase(page), { timeout: 1000 }).not.toBe('on');
      await expectPageAsUsual(page);
      await expect(page).toHaveURL('/'); // the click that skipped it opened nothing
    });
  }

  test('waits for a page that was loaded before it is shown', async ({ page }) => {
    await page.addInitScript(() => {
      let shown = false;
      Object.defineProperty(document, 'visibilityState', {
        get: () => (shown ? 'visible' : 'hidden'),
      });
      document.addEventListener('test-show', () => {
        shown = true;
        document.dispatchEvent(new Event('visibilitychange'));
      });
      document.addEventListener('ahlan-intro-playing', () =>
        document.documentElement.setAttribute('data-test-played', ''),
      );
    });
    await page.goto('/');
    await page.waitForTimeout(3000); // longer than a shown page would wait for the app
    expect(await phase(page)).toBe('on');
    await expect(page.locator('html')).not.toHaveAttribute('data-test-played');

    await page.evaluate(() => document.dispatchEvent(new Event('test-show')));

    await expect(page.locator('html')).toHaveAttribute('data-test-played');
    await expectPageAsUsual(page);
  });

  test('never plays under reduced motion', async ({ page }) => {
    await page.emulateMedia({ reducedMotion: 'reduce' });
    await page.goto('/');
    expect(await phase(page)).toBeNull();
    await expectPageAsUsual(page);
  });

  test('never stands before a search link or another page', async ({ page }) => {
    for (const path of ['/?from=TUN&to=CDG', '/hotels', '/help']) {
      await page.goto(path);
      expect(await phase(page)).toBeNull();
    }
  });

  test('gives way to the page if the app is slow to start', async ({ page }) => {
    await page.route(/\.js$/, (route) =>
      route.request().url().includes('intro-gate') ? route.continue() : route.abort(),
    );
    await page.goto('/');
    // It gives way after 2.7s: well before the 5.5s an intro that plays may take.
    await expect.poll(() => phase(page), { timeout: 4500 }).toBeNull();
    await expect(page.getByRole('heading', { level: 1 })).toBeAttached();
  });

  test('smooth scrolling keeps the page still behind an open dialog', async ({ page }) => {
    await page.emulateMedia({ reducedMotion: 'no-preference' });
    await page.goto('/');
    await page.keyboard.press('Escape');
    await expect(page.locator('html')).toHaveClass(/lenis/);
    await page.mouse.move(600, 600);
    await page.mouse.wheel(0, 300);
    await expect.poll(() => page.evaluate(() => scrollY)).toBeGreaterThan(200);
    await expect(page.locator('.site-header')).toHaveClass(/scrolled/);

    await page.evaluate(() => scrollTo(0, 0));
    await page.locator('#departureDate').click();
    await expect(page.getByRole('dialog')).toBeVisible();
    const before = await page.evaluate(() => scrollY);
    await page.getByRole('dialog').hover();
    await page.mouse.wheel(0, 300);
    await page.waitForTimeout(500);
    expect(await page.evaluate(() => scrollY)).toBe(before);
  });

  test('a page opened while the last one is still gliding starts at its top', async ({ page }) => {
    await page.goto('/');
    await page.keyboard.press('Escape');
    await expect(page.locator('html')).toHaveClass(/lenis/);
    await page.mouse.move(600, 600);
    await page.mouse.wheel(0, 900);
    await page.waitForTimeout(120);
    await page.locator('.site-header').getByRole('link', { name: /My trips/ }).first().click();
    await expect(page).not.toHaveURL('/');
    await page.waitForTimeout(1000);
    expect(await page.evaluate(() => scrollY)).toBe(0);
  });
});
