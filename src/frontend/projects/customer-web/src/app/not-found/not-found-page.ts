import { ChangeDetectionStrategy, Component, RESPONSE_INIT, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { PageBand } from '../ui/page-band';

/**
 * "Not found" (CUS-24): the wildcard route. The server sends it with status 404 and `no-store`: the wildcard's server
 * route sets them (app.routes.server.ts), and the page sets them too, for an address that a server route renders on
 * demand but the app does not know (an unknown legal slug, `legal/unknown`). It never shows the address that was asked
 * for, so nothing from the URL is reflected into the page.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, PageBand],
  selector: 'app-not-found-page',
  templateUrl: './not-found-page.html',
  styleUrl: '../ui/support-page.css',
})
export class NotFoundPage {
  protected readonly links = [
    { label: 'Search flights', path: '/' },
    { label: 'Search hotels', path: '/hotels' },
    { label: 'Manage your bookings', path: '/trips' },
    { label: 'Help and support', path: '/help' },
  ] as const;

  constructor() {
    // Set only in a server render (null in the browser and in a prerender).
    const response = inject(RESPONSE_INIT, { optional: true });
    if (response) {
      response.status = 404;
      if (response.headers instanceof Headers) {
        response.headers.set('Cache-Control', 'no-store');
      }
    }
  }
}
