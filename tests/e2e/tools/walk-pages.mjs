// Opens pages of a running site at several widths, takes a picture of each, and reports accessibility violations, sideways
// scrolling and page errors. For looking at a design change; the real tests are in specs/. See tools/README.md.
//   node tools/walk-pages.mjs [--site=customer|admin] [--widths=360,768,1440] [--signed-in] [--out=<name>] [page …]
import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { parseArgs } from 'node:util';
import { chromium, devices } from '@playwright/test';
import { signInCustomerForDevelopment, signInStaffForDevelopment } from '../support/api.ts';
import {
  collectPageErrors,
  expectNoAccessibilityViolations,
  expectNoHorizontalScroll,
  responsiveWidths,
} from '../support/page-checks.ts';

// The dev servers of tools/start-local.mjs, and its local test people (CLAUDE.md).
const sites = {
  customer: {
    url: 'http://localhost:4200',
    pages: ['/', '/hotels', '/flights/tunis-to-paris', '/trips', '/help', '/legal/terms', '/account', '/sign-in', '/no-such-page'],
    signIn: (page) => signInCustomerForDevelopment(page, '0c0de000-0000-4000-8000-00000000c001'),
  },
  admin: {
    url: 'http://localhost:4201',
    pages: ['/'],
    signIn: (page) => signInStaffForDevelopment(page, '0c0de000-0000-4000-8000-0000000000a1'),
  },
};

const { values, positionals } = parseArgs({
  allowPositionals: true,
  options: {
    site: { type: 'string', default: 'customer' },
    widths: { type: 'string', default: responsiveWidths.join(',') },
    out: { type: 'string', default: 'pages' },
    'signed-in': { type: 'boolean', default: false },
  },
});
const site = Object.hasOwn(sites, values.site) ? sites[values.site] : undefined;
const widths = values.widths.split(',').map(Number);
if (!site || !/^[\w-]+$/.test(values.out) || widths.some((width) => !(width >= 200 && width <= 4000))) {
  console.error('Use --site=customer or admin, --widths=360,1440 and --out=<a plain name>.');
  process.exit(1);
}
// Named without the first slash ("trips", "home"): Git Bash turns "/trips" into a Windows path.
if (positionals.some((path) => /^[A-Za-z]:/.test(path))) {
  console.error('Name pages without the first slash, for example: home trips legal/terms');
  process.exit(1);
}
const pages =
  positionals.length > 0
    ? positionals.map((path) => (path === 'home' ? '/' : `/${path.replace(/^\/+/, '')}`))
    : site.pages;

const folder = join(import.meta.dirname, '..', 'test-results', 'walk', values.out); // git-ignored
mkdirSync(folder, { recursive: true });

const firstLines = (error) => error.message.replace(/\u001b\[[0-9;]*m/g, '').split('\n').filter((line) => /^\s*[+]\s+"/.test(line)).map((line) => line.trim().slice(1).trim()).join('\n      ') || error.message.split('\n')[0];

const browser = await chromium.launch();
let problems = 0;
try {
  for (const width of widths) {
    const context = await browser.newContext({
      ...devices['Desktop Chrome'],
      baseURL: site.url,
      viewport: { width, height: 900 },
      reducedMotion: 'reduce', // the same picture every time
    });
    if (values['signed-in']) {
      const page = await context.newPage();
      await page.goto('/');
      await site.signIn(page);
      await page.close();
    }
    for (const path of pages) {
      const page = await context.newPage();
      const found = collectPageErrors(page);
      const response = await page.goto(path, { waitUntil: 'networkidle' });
      if (response.status() >= 500) {
        found.push(`status ${response.status()}`);
      }
      for (const check of [expectNoHorizontalScroll, expectNoAccessibilityViolations]) {
        await check(page).catch((error) => found.push(firstLines(error)));
      }
      const name = `${values.site}-${path.replace(/[^\w-]+/g, '_').replace(/^_|_$/g, '') || 'home'}-${width}.png`;
      await page.screenshot({ path: join(folder, name), fullPage: true });
      console.log(`${found.length === 0 ? 'ok     ' : 'PROBLEM'} ${path} at ${width} px`);
      found.forEach((problem) => console.log(`      ${problem}`));
      problems += found.length;
      await page.close();
    }
    await context.close();
  }
} catch (error) {
  console.error(`${error.message.split('\n')[0]}\nIs the site running? Start it with: node tools/start-local.mjs`);
  problems++;
} finally {
  await browser.close();
}
console.log(`\n${problems} problem(s). Pictures: ${folder}`);
process.exitCode = problems === 0 ? 0 : 1;
