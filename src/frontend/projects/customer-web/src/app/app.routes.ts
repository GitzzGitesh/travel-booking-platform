import { Routes } from '@angular/router';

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
    path: 'booking/:orderId',
    title: 'Your booking | Ahlan Trips',
    loadComponent: () => import('./booking/booking-page').then((m) => m.BookingPage),
  },
  {
    path: 'booking/:orderId/itinerary',
    title: 'Itinerary | Ahlan Trips',
    loadComponent: () => import('./booking/itinerary-page').then((m) => m.ItineraryPage),
  },
];
