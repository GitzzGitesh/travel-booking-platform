import { createHash } from 'node:crypto';
import { contentSecurityPolicy, inlineScriptHashes } from './security-headers';
import { cacheControl } from './static-cache';

const hashOf = (code: string) => `'sha256-${createHash('sha256').update(code).digest('base64')}'`;

describe('inlineScriptHashes', () => {
  it('hashes each inline script once, not files or data', () => {
    const page =
      '<script src="/main.js"></script><script>run()</script>' +
      '<script id="ng-state" type="application/json">{"a":1}</script>' +
      '<script type="text/javascript" id="x">\nother()\n</script >';

    expect(inlineScriptHashes([page, '<script>run()</script>'])).toEqual(
      [hashOf('run()'), hashOf('\nother()\n')].sort(),
    );
  });
});

describe('contentSecurityPolicy', () => {
  const directives = new Map(
    contentSecurityPolicy(["'sha256-abc'"])
      .split('; ')
      .map((directive) => [directive.split(' ')[0], directive.split(' ').slice(1)]),
  );

  it('F159_never_allows_any_inline_script_or_eval', () => {
    expect(directives.get('script-src')).toEqual([
      "'self'",
      "'sha256-abc'",
      'https://js.stripe.com',
      'https://*.js.stripe.com',
    ]);
  });

  it('F159_forbids_framing_and_allows_the_frames_of_Stripe', () => {
    expect(directives.get('frame-ancestors')).toEqual(["'none'"]);
    expect(directives.get('frame-src')).toContain('https://hooks.stripe.com'); // 3-D Secure
    expect(directives.get('connect-src')).toEqual(["'self'", 'https://api.stripe.com']);
  });
});

describe('cacheControl', () => {
  it.each([
    ['main-RGUQ6WW6.js', 'public, max-age=31536000, immutable'],
    ['chunk-1lEF--Ka.js', 'public, max-age=31536000, immutable'],
    ['chunk-pjAnn-qo.js', 'public, max-age=31536000, immutable'],
    ['styles-6DEMK467.css', 'public, max-age=31536000, immutable'],
    ['media\\inter-AB12CD34.woff2', 'public, max-age=31536000, immutable'],
    ['intro-gate.js', 'public, max-age=86400'],
    ['images\\hero\\intro-sky-2000.webp', 'public, max-age=86400'],
    ['fonts/inter-latin.woff2', 'public, max-age=86400'],
    ['favicon.ico', 'public, max-age=86400'],
    ['index.html', 'no-cache'],
    ['errors\\500.html', 'no-store'],
  ])('%s: %s', (path, expected) => {
    expect(cacheControl(path)).toBe(expected);
  });
});
