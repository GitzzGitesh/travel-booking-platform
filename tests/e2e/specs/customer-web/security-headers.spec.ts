import { expect, test } from '@playwright/test';
import { collectPageErrors } from '../../support/page-checks';

// The site's own server (ADR 0059): security headers, compression and caching, as a browser receives them.
const pages = [
  ['/', 200],
  ['/hotels', 200],
  ['/flights/tunis-to-paris', 200],
  ['/help', 200],
  ['/legal/privacy', 200],
  ['/sign-in', 200],
  ['/booking/3f0c6b9e-0000-4000-8000-000000000000', 200],
  ['/no-such-page', 404],
  ['/errors/500.html', 200],
] as const;

test('F159 every kind of page sends the security headers and runs under them', async ({ page }) => {
  await page.route('**/api/**', (route) => route.fulfill({ status: 401, body: '' }));
  const refused: string[] = [];
  page.on('console', (message) => {
    if (message.text().includes('Content Security Policy')) refused.push(message.text());
  });

  for (const [path, status] of pages) {
    const response = await page.goto(path);
    const headers = response!.headers();

    expect(response!.status(), path).toBe(status);
    expect(headers['x-content-type-options'], path).toBe('nosniff');
    expect(headers['x-frame-options'], path).toBe('DENY');
    expect(headers['referrer-policy'], path).toBe('strict-origin-when-cross-origin');
    expect(headers['strict-transport-security'], path).toBe('max-age=2592000');
    const csp = headers['content-security-policy'];
    expect(csp, path).toContain("frame-ancestors 'none'");
    const scripts = csp.split('; ').find((directive) => directive.startsWith('script-src'));
    expect(scripts, path).not.toMatch(/unsafe-inline|unsafe-eval|unsafe-hashes/);
    await page.waitForLoadState('load');
  }
  expect(refused).toEqual([]);
});

test('F159 a script injected into a page does not run', async ({ page }) => {
  await page.goto('/help');

  const ran = await page.evaluate(() => {
    const script = document.createElement('script');
    script.textContent = 'window.injected = true';
    document.body.append(script);
    document.body.insertAdjacentHTML('beforeend', '<img src="/x" onerror="window.injected = true">');
    return new Promise((resolve) => {
      setTimeout(() => resolve('injected' in window), 500);
    });
  });

  expect(ran).toBe(false);
});

// No request leaves the machine: the browser applies the policy before the test answers in Stripe's place.
test('the policy lets Stripe load its script and its frames, and nobody else', async ({ page }) => {
  await page.route(/^https:\/\//, (route) =>
    route.fulfill(
      route.request().resourceType() === 'script'
        ? { contentType: 'text/javascript', body: 'window.loaded = (window.loaded ?? 0) + 1' }
        : { contentType: 'text/html', body: 'ok' },
    ),
  );
  await page.goto('/help');

  const load = (tag: 'script' | 'iframe', src: string) =>
    page.evaluate(
      ([name, url]) =>
        new Promise<string>((resolve) => {
          document.addEventListener('securitypolicyviolation', () => resolve('refused'), {
            once: true,
          });
          const element = document.createElement(name) as HTMLScriptElement | HTMLIFrameElement;
          element.onload = () => setTimeout(() => resolve('loaded'), 50);
          element.src = url;
          document.body.append(element);
        }),
      [tag, src] as const,
    );

  expect(await load('script', 'https://js.stripe.com/v3/')).toBe('loaded');
  expect(await load('iframe', 'https://js.stripe.com/v3/elements.html')).toBe('loaded');
  expect(await load('iframe', 'https://hooks.stripe.com/3d_secure')).toBe('loaded');
  expect(await load('script', 'https://evil.example/x.js')).toBe('refused');
  expect(await load('iframe', 'https://evil.example/')).toBe('refused');
});

test('pages and scripts are compressed; only versioned files are kept for a year', async ({
  page,
  request,
}) => {
  const errors = collectPageErrors(page);
  const home = await request.get('/');
  const main = /src="(main-[\w-]+\.js)"/.exec(await home.text())![1];
  const script = await request.get(`/${main}`);
  const photo = await request.get('/images/hero/flights-1280.webp');

  expect(home.headers()['content-encoding']).toMatch(/^(br|gzip)$/);
  expect(home.headers()['cache-control']).toBe('no-cache');
  expect(script.headers()['content-encoding']).toMatch(/^(br|gzip)$/);
  expect(script.headers()['cache-control']).toBe('public, max-age=31536000, immutable');
  expect(photo.headers()['content-encoding']).toBeUndefined(); // a picture is compressed already
  expect(photo.headers()['cache-control']).toBe('public, max-age=86400');
  await page.goto('/');
  expect(errors).toEqual([]);
});
