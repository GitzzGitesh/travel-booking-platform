# 0059. Security headers and compression on the customer site's server

- **Status:** Accepted (2027-01-02; the compression library was approved by the product owner)
- **Date:** 2027-01-02
- **Deciders:** Product owner (audit batch 2), Claude (delegated details)
- **Related:** [0006](0006-payments-stripe-manual-capture.md) (Stripe.js), [0009](0009-frontend-applications-and-rendering.md) (SSR), [0055](0055-home-page-intro-and-lenis-smooth-scrolling.md) (intro); `AUDIT_REPORT.md` S-1, P-1, P-5; failure scenario F-159.

## Context

The customer site's own server sent no security headers and no compression. Its pages hold a few inline scripts that Angular writes (event replay, stylesheet switch), which a strict Content Security Policy blocks unless each is allowed.

## Decision

1. **The server sends the headers** (`security-headers.ts`), so they hold whatever the hosting is (Q2): CSP, `X-Frame-Options`, `nosniff`, `Referrer-Policy`, `Permissions-Policy` and HSTS.
2. **Scripts are allowed by hash,** computed once at startup from the HTML files of our own build. Never `unsafe-inline` or `eval`, and never a hash taken from a rendered response, which would approve an injected script too. If the files cannot be read, the policy is stricter, not weaker.
3. **Stripe:** only the Stripe.js addresses Stripe publishes, for scripts, frames (3-D Secure included) and calls.
4. **Styles keep `'unsafe-inline'`:** Angular adds component styles and the animations set style attributes while the page runs.
5. **Compression: `compression` 1.8** (MIT, maintained by the Express team, whose server we already use), Brotli or gzip.
6. The development server sends no CSP: its live reload needs inline scripts.

## Consequences

- An inline script added to a page works only if the build writes it into an HTML file. The 404 page is rendered on request, so its scripts must also occur in a built page; the E2E journeys fail on any refused script.
- Another outside script, frame or API (analytics, maps) needs a change here. That is intended.
- Compression costs processor time on each request. A CDN in front (Q2) should cache the versioned files.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| A nonce per response | The pages are built ahead, so each response would have to be rewritten |
| Angular's `autoCsp` | Preview only, and it sets a `<meta>` policy, which cannot forbid framing |
| Files compressed at build time | Angular serves the built pages from inside its server code, not from files, so they would stay uncompressed; choosing the files also needs a library |
| Compression at the hosting edge only | There is no hosting yet |
