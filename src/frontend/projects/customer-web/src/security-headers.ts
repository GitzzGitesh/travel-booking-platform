import type { RequestHandler } from 'express';
import { createHash } from 'node:crypto';

/** Stripe.js and its frames, as Stripe publishes them (docs.stripe.com/security/guide). Nothing else outside is allowed. */
const stripe = {
  script: 'https://js.stripe.com https://*.js.stripe.com',
  frame: 'https://js.stripe.com https://*.js.stripe.com https://hooks.stripe.com',
  connect: 'https://api.stripe.com',
};

/**
 * The CSP hash of every inline script in our built pages (Angular's event replay and stylesheet switch). Only the build's
 * own files are given here, never a rendered response: a script injected into a page must not be allowed by its own hash.
 */
export function inlineScriptHashes(pages: readonly string[]): string[] {
  const hashes = new Set<string>();
  for (const page of pages) {
    for (const [, attributes, code] of page.matchAll(
      /<script\b([^>]*)>([\s\S]*?)<\/script\b[^>]*>/gi,
    )) {
      if (!/\bsrc=|type="application\/json"/i.test(attributes)) {
        hashes.add(`'sha256-${createHash('sha256').update(code).digest('base64')}'`);
      }
    }
  }
  return [...hashes].sort();
}

/**
 * Scripts: our own files, our build's inline scripts by hash, and Stripe; never 'unsafe-inline' or eval. Styles keep
 * 'unsafe-inline': Angular adds its components' styles, and the animations set style attributes, while the page runs.
 */
export function contentSecurityPolicy(scriptHashes: readonly string[]): string {
  return [
    `default-src 'self'`,
    `script-src ${["'self'", ...scriptHashes, stripe.script].join(' ')}`,
    `style-src 'self' 'unsafe-inline'`,
    `img-src 'self' data:`,
    `connect-src 'self' ${stripe.connect}`,
    `frame-src ${stripe.frame}`,
    `object-src 'none'`,
    `base-uri 'self'`,
    `form-action 'self'`,
    `frame-ancestors 'none'`,
  ].join('; ');
}

/** The security headers of every response. `csp` is null only under the development server, which needs inline scripts. */
export function securityHeaders(csp: string | null): RequestHandler {
  return (_req, res, next) => {
    res.set({
      'X-Content-Type-Options': 'nosniff',
      'X-Frame-Options': 'DENY',
      'Referrer-Policy': 'strict-origin-when-cross-origin',
      'Permissions-Policy': 'camera=(), geolocation=(), microphone=()',
      // 30 days, as the Api. Browsers ignore it over plain http.
      'Strict-Transport-Security': 'max-age=2592000',
    });
    if (csp !== null) {
      res.set('Content-Security-Policy', csp);
    }
    next();
  };
}
