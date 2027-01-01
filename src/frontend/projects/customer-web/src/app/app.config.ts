import { provideHttpClient, withFetch, withInterceptors } from '@angular/common/http';
import { ApplicationConfig, inject, provideBrowserGlobalErrorListeners } from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { provideClientHydration } from '@angular/platform-browser';
import {
  TitleStrategy,
  type ActivatedRouteSnapshot,
  type ViewTransitionInfo,
  provideRouter,
  withInMemoryScrolling,
  withViewTransitions,
} from '@angular/router';
import { routes } from './app.routes';
import { customerApiInterceptor } from './customer-session';
import { SeoTitleStrategy } from './seo/seo-title-strategy';
import { SharedPhoto } from './ui/shared-photo';

/** The two search pages, between which the product switch's pill slides (styles.css, product-pill). */
const searchPaths = new Set(['', 'hotels']);

function leafPath(route: ActivatedRouteSnapshot): string | undefined {
  let leaf = route;
  while (leaf.firstChild) {
    leaf = leaf.firstChild;
  }
  return leaf.routeConfig?.path;
}

/**
 * Only switching between the flight and hotel searches animates; every other navigation (a query change included)
 * changes the page with no view transition (the new page's own fade and rise is CSS: styles.css, page-in), as it does under reduced motion and where the browser has no View Transitions API (the
 * router then never starts one). Its transition runs with no animation (styles.css, html.vt-instant) rather than being
 * skipped: skipping rejects the transition's promises, which the router reports as console errors.
 *
 * The one other animated navigation: a home card opening a search page (a destination's flight search) whose photo frame
 * the card marked on click (ui/shared-photo.ts). Its photo grows into the search hero's photograph (styles.css,
 * html.vt-shared) while the rest of the page still changes at once. Once the page has updated, the card's frame loses
 * the name and the hero's photograph takes it, so the two are one shared element across the change.
 */
function onlyProductSwitch({ transition, from, to }: ViewTransitionInfo): void {
  const before = leafPath(from);
  const after = leafPath(to);
  const reduced =
    typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches;
  const root = inject(DOCUMENT).documentElement;
  // The two searches switch under the sliding pill; any other new page fades and rises (styles.css, page-in).
  root.dataset['enter'] =
    searchPaths.has(before ?? '-') && searchPaths.has(after ?? '-') ? 'none' : 'page';
  const photo = inject(SharedPhoto).take();
  if (photo) {
    const unname = (): void => {
      photo.style.removeProperty('view-transition-name');
    };
    if (!reduced && searchPaths.has(before ?? '-') && searchPaths.has(after ?? '-')) {
      const done = (): void => root.classList.remove('vt-shared');
      transition.updateCallbackDone.then(() => {
        unname();
        root.classList.add('vt-shared');
      }, unname);
      transition.finished.then(done, done);
      return;
    }
    unname();
  }
  if (
    reduced ||
    before === after ||
    !searchPaths.has(before ?? '-') ||
    !searchPaths.has(after ?? '-')
  ) {
    const done = (): void => root.classList.remove('vt-instant');
    root.classList.add('vt-instant');
    transition.finished.then(done, done);
  }
}

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    // A new page opens at its top (the search pages are long now); Back returns to where the customer was.
    provideRouter(
      routes,
      withInMemoryScrolling({ scrollPositionRestoration: 'enabled' }),
      withViewTransitions({
        skipInitialTransition: true,
        onViewTransitionCreated: onlyProductSwitch,
      }),
    ),
    { provide: TitleStrategy, useExisting: SeoTitleStrategy },
    provideClientHydration(),
    // The generated client calls the API on the same origin (/api/...): the dev server proxies it
    // (proxy.conf.json); deployed environments route /api to the Api host (hosting story).
    provideHttpClient(withFetch(), withInterceptors([customerApiInterceptor])),
  ],
};
