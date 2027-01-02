import { Routes } from '@angular/router';
import { knownLandingRoute, landingHeading, landingRouteFor } from './home/landing-routes';
import { knownLegalPage, legalPageFor } from './legal/legal-pages';
import type { PageDescription } from './seo/seo-title-strategy';

/** What a public page is, for search engines (seo/seo-title-strategy.ts). Facts only: no price, no claim. */
const description = (text: PageDescription) => ({ description: text });

// Every route here except the wildcard needs its own entry in app.routes.server.ts: the server's wildcard renders the
// 404 page with status 404, so a page left out would be served as "not found" (app.routes.spec.ts checks it).
export const routes: Routes = [
  {
    path: '',
    title: 'Search flights | Ahlan Trips',
    data: description(
      'Search and book flights with Ahlan Trips, a travel agency in Tunis. Every fare is checked with the airline before you pay.',
    ),
    loadComponent: () => import('./flights/flight-search-page').then((m) => m.FlightSearchPage),
  },
  {
    // One page per suggested route (CUS-25, home/landing-routes.ts): the same search, filled in. Any other is a 404.
    path: 'flights/:route',
    title: (route) =>
      `${landingHeading(landingRouteFor(route.paramMap.get('route'))!)} | Ahlan Trips`,
    canMatch: [knownLandingRoute],
    data: description((route) => {
      const { from, to } = landingRouteFor(route.paramMap.get('route'))!;
      return `Search flights from ${from.city} (${from.code}) to ${to.city} (${to.code}) with Ahlan Trips, a travel agency in Tunis. Every fare is checked with the airline before you pay.`;
    }),
    loadComponent: () => import('./flights/flight-search-page').then((m) => m.FlightSearchPage),
  },
  {
    path: 'hotels',
    title: 'Search hotels | Ahlan Trips',
    data: description(
      'Search and book hotel stays with Ahlan Trips, a travel agency in Tunis. See the cancellation terms before you pay.',
    ),
    loadComponent: () => import('./hotels/hotel-search-page').then((m) => m.HotelSearchPage),
  },
  {
    path: 'trips',
    title: 'My trips | Ahlan Trips',
    loadComponent: () => import('./trips/trips-page').then((m) => m.TripsPage),
  },
  {
    path: 'account',
    title: 'Your account | Ahlan Trips',
    loadComponent: () => import('./account/account-page').then((m) => m.AccountPage),
  },
  {
    path: 'account/wishlist',
    title: 'Wishlist | Ahlan Trips',
    loadComponent: () => import('./account/wishlist-page').then((m) => m.WishlistPage),
  },
  {
    path: 'account/price-alerts',
    title: 'Price alerts | Ahlan Trips',
    loadComponent: () => import('./account/price-alerts-page').then((m) => m.PriceAlertsPage),
  },
  {
    path: 'account/wallet',
    title: 'Wallet | Ahlan Trips',
    loadComponent: () => import('./account/wallet-page').then((m) => m.WalletPage),
  },
  {
    path: 'account/notifications',
    title: 'Notifications | Ahlan Trips',
    loadComponent: () => import('./account/notifications-page').then((m) => m.NotificationsPage),
  },
  {
    // Every sign-in starts here (ADR 0052): sign in or create an account, and the cancelled or failed returns.
    path: 'sign-in',
    title: 'Sign in | Ahlan Trips',
    loadComponent: () => import('./sign-in/sign-in-page').then((m) => m.SignInPage),
  },
  {
    path: 'booking/:orderId',
    title: 'Your booking | Ahlan Trips',
    loadComponent: () => import('./booking/booking-page').then((m) => m.BookingPage),
  },
  {
    path: 'booking/:orderId/itinerary',
    title: 'Itinerary | Ahlan Trips',
    loadComponent: () => import('./booking/itinerary-page').then((m) => m.ItineraryPage),
  },
  {
    path: 'help',
    title: 'Help and support | Ahlan Trips',
    data: description(
      'How to find your booking and its references, ask to cancel, and reach the Ahlan Trips team in Tunis.',
    ),
    loadComponent: () => import('./help/help-page').then((m) => m.HelpPage),
  },
  {
    // Only the four legal slugs match (legal/legal-pages.ts); any other falls through to the 404 page.
    path: 'legal/:page',
    title: (route) => `${legalPageFor(route.paramMap.get('page'))?.title} | Ahlan Trips`,
    canMatch: [knownLegalPage],
    loadComponent: () => import('./legal/legal-page').then((m) => m.LegalPage),
  },
  {
    // Last: anything else is "not found" (the server sends it with status 404, app.routes.server.ts).
    path: '**',
    title: 'Page not found | Ahlan Trips',
    loadComponent: () => import('./not-found/not-found-page').then((m) => m.NotFoundPage),
  },
];
