import { RenderMode, ServerRoute } from '@angular/ssr';
import { landingRoutes } from './home/landing-routes';
import { legalPages } from './legal/legal-pages';

// Per-route render modes (ADR 0009): public pages are prerendered; booking and authenticated pages are client-rendered.
// Every app route has its own entry (app.routes.spec.ts checks it): the wildcard renders the 404 page on the server
// with status 404, so a page left out would be served as "not found".
export const serverRoutes: ServerRoute[] = [
  {
    // Flight search: the form shell is static; searching happens in the browser.
    path: '',
    renderMode: RenderMode.Prerender,
  },
  {
    // One prerendered page per suggested route (CUS-25); any other slug reaches the 404 below.
    path: 'flights/:route',
    renderMode: RenderMode.Prerender,
    getPrerenderParams: async () => landingRoutes.map((route) => ({ route: route.slug })),
  },
  {
    // Hotel search (ADR 0030): a public page like flight search; searching happens in the browser.
    path: 'hotels',
    renderMode: RenderMode.Prerender,
  },
  {
    // Help and support (CUS-24): static facts only.
    path: 'help',
    renderMode: RenderMode.Prerender,
  },
  {
    // The legal page shells (CUS-23): one prerendered page per known slug.
    path: 'legal/:page',
    renderMode: RenderMode.Prerender,
    getPrerenderParams: async () => legalPages.map((page) => ({ page: page.slug })),
  },
  // Signed-in and booking pages: rendered in the browser only, never on the server (ADR 0028: no cookie is forwarded).
  { path: 'trips', renderMode: RenderMode.Client },
  { path: 'account', renderMode: RenderMode.Client },
  { path: 'account/wishlist', renderMode: RenderMode.Client },
  { path: 'account/price-alerts', renderMode: RenderMode.Client },
  { path: 'account/wallet', renderMode: RenderMode.Client },
  { path: 'account/notifications', renderMode: RenderMode.Client },
  { path: 'sign-in', renderMode: RenderMode.Client }, // reads the session and the query (ADR 0052)
  { path: 'booking/:orderId', renderMode: RenderMode.Client },
  { path: 'booking/:orderId/itinerary', renderMode: RenderMode.Client },
  {
    // Anything else: the branded "not found" page with a real 404, never cached.
    path: '**',
    renderMode: RenderMode.Server,
    status: 404,
    headers: { 'Cache-Control': 'no-store' },
  },
];
