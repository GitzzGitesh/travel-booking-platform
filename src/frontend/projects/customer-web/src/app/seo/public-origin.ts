import { InjectionToken, TransferState, inject, makeStateKey } from '@angular/core';

/**
 * The site's public origin (`https://www.example.com`), or null while it has none (open question Q32): only the
 * production site is given one, so no other environment is ever indexed (F-145). https only, with no path.
 */
export function publicOrigin(value: string | undefined): string | null {
  try {
    const url = new URL(value ?? '');
    return url.protocol === 'https:' && url.pathname === '/' && !url.search && !url.hash
      ? url.origin
      : null;
  } catch {
    return null;
  }
}

/** Written by the server's render (app.config.server.ts), read by the browser. */
export const publicOriginKey = makeStateKey<string | null>('public-origin');

export const PUBLIC_ORIGIN = new InjectionToken<string | null>('PUBLIC_ORIGIN', {
  providedIn: 'root',
  factory: () => inject(TransferState).get(publicOriginKey, null),
});
