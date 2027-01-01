import { HttpErrorResponse } from '@angular/common/http';
import { isPlatformBrowser } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  PLATFORM_ID,
  afterNextRender,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import {
  Api,
  getOrder,
  getOrderTravellers,
  type OrderItemResponse,
  type OrderResponse,
} from '@travel-booking/api-client';
import { CustomerSession } from '../customer-session';
import { bookedFlight, localDate, localTime } from '../flights/flight-format';
import { boardLabel } from '../hotels/hotel-format';
import { cancellationTermsText } from './cancellation-terms';
import { PriceBreakdown } from './price-breakdown';
import { TripDocument } from './trip-document';
import { PageBand } from '../ui/page-band';

type PageState =
  | { kind: 'loading' }
  | { kind: 'signed-out' }
  | { kind: 'not-found' }
  | { kind: 'error' }
  | { kind: 'ready'; order: OrderResponse };

/** "Mon 19 Oct, 07:05 (Europe/London)": an airport's local time as booked, never converted, with its zone. */
function atAirport(localDateTime: string, zone: string | null): string {
  return `${localDate(localDateTime)}, ${localTime(localDateTime)} (${zone ?? 'local time'})`;
}

function itemView(item: OrderItemResponse) {
  const flight = item.flight;
  const hotel = item.hotel;
  return {
    itemId: item.itemId,
    reference: item.bookingReference,
    cabin: flight?.cabin ?? null,
    segments: (flight?.legs ?? []).flatMap((leg) =>
      leg.segments.map((s) => ({
        flight: bookedFlight(s), // "Tunisair TU712", or the number alone (F-135)
        route: `${s.origin} to ${s.destination}`,
        departs: atAirport(s.departureLocal, s.originTimeZone),
        arrives: atAirport(s.arrivalLocal, s.destinationTimeZone),
      })),
    ),
    tickets: item.ticketNumbers ?? [],
    stay: hotel
      ? {
          hotel: hotel.hotel,
          address: hotel.address,
          dates: `${localDate(hotel.checkIn)} – ${localDate(hotel.checkOut)} (${hotel.nights} ${hotel.nights === 1 ? 'night' : 'nights'})`,
          room: `${hotel.room}, ${boardLabel(hotel.board)}`,
          terms: cancellationTermsText(item.cancellation, hotel.timeZone),
        }
      : null,
    breakdown: item.priceBreakdown,
  };
}

/**
 * The printable itinerary of the customer's own booking (CUS-16): references, flights in each airport's local time
 * with its zone, ticket numbers, the stay and the price as the server states them, and the travellers' names only
 * (never their documents), and the same bookings as a PDF (ADR 0053). The airline's e-ticket record stays authoritative (Q23). Client-rendered (the
 * `**` server route); printing is asked only in the browser.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, PriceBreakdown, TripDocument, PageBand],
  selector: 'app-itinerary-page',
  styleUrl: './itinerary-page.css',
  templateUrl: './itinerary-page.html',
})
export class ItineraryPage {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly platformId = inject(PLATFORM_ID);
  protected readonly session = inject(CustomerSession);

  protected readonly orderId = inject(ActivatedRoute).snapshot.paramMap.get('orderId') ?? '';
  protected readonly state = signal<PageState>({ kind: 'loading' });
  protected readonly travellers = signal<readonly string[]>([]);

  /** Only what is confirmed is on the itinerary. */
  protected readonly items = computed(() => {
    const state = this.state();
    return state.kind === 'ready'
      ? state.order.items.filter((i) => i.status === 'Confirmed').map(itemView)
      : [];
  });
  protected readonly travellersLabel = computed(() =>
    this.items().every((i) => i.stay) ? 'Guests' : 'Travellers',
  );

  // As on the booking page (BUG-003): once signed out, nothing of this booking stays on screen.
  private readonly clearOnSignOut = effect(() => {
    if (this.session.state().kind !== 'signed-out' || this.state().kind === 'signed-out') {
      return;
    }
    this.travellers.set([]);
    this.state.set({ kind: 'signed-out' });
  });

  constructor() {
    afterNextRender(() => void this.load());
  }

  protected signIn(): void {
    this.session.openSignIn(this.router.url);
  }

  protected print(): void {
    if (isPlatformBrowser(this.platformId)) {
      window.print();
    }
  }

  private async load(): Promise<void> {
    await this.session.load();
    if (!this.session.signedIn()) {
      this.state.set({
        kind: this.session.state().kind === 'unavailable' ? 'error' : 'signed-out',
      });
      return;
    }
    try {
      const order = await this.api.invoke(getOrder, { orderId: this.orderId });
      this.state.set({ kind: 'ready', order });
      if (this.items().length) {
        void this.readTravellers();
      }
    } catch (error) {
      this.state.set(
        error instanceof HttpErrorResponse && error.status === 404
          ? { kind: 'not-found' }
          : error instanceof HttpErrorResponse && error.status === 401
            ? { kind: 'signed-out' }
            : { kind: 'error' },
      );
    }
  }

  // Names only, in order: never a document. Left out when they cannot be read.
  private async readTravellers(): Promise<void> {
    try {
      const saved = await this.api.invoke(getOrderTravellers, { orderId: this.orderId });
      if (this.session.state().kind === 'signed-out') {
        return;
      }
      this.travellers.set(
        [...saved.travellers]
          .sort((a, b) => a.position - b.position)
          .map((t) => [t.givenNames, t.surname].filter(Boolean).join(' '))
          .filter((name) => name.length > 0),
      );
    } catch {
      this.travellers.set([]);
    }
  }
}
