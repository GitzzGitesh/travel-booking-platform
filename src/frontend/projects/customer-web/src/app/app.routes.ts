import { Routes } from '@angular/router';
import { knownLegalPage, legalPageFor } from './legal/legal-pages';

// Every route here except the wildcard needs its own entry in app.routes.server.ts: the server's wildcard renders the
// 404 page with status 404, so a page left out would be served as "not found" (app.routes.spec.ts checks it).
export const routes: Routes = [
  {
    path: '',
    title: 'Search flights | Ahlan Trips',
    loadComponent: () => import('./flights/flight-search-page').then((m) => m.FlightSearchPage),
  },
  {
    path: 'hotels',
    title: 'Search hotels | Ahlan Trips',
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
