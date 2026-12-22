import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  afterNextRender,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import {
  Api,
  listMyOrders,
  type OrderItemResponse,
  type OrderResponse,
} from '@travel-booking/api-client';
import { CustomerSession } from '../customer-session';
import { formatMoney, instantDate, localDate } from '../flights/flight-format';
import { orderStatusLabel } from '../booking/order-status';

type When = 'upcoming' | 'past';

/**
 * "My trips" (ADR 0029): the signed-in customer's own orders, newest first, a page at a time. Read-only: each opens on
 * its booking page, where a cancellation can be requested. Each trip is set as an itinerary (route codes or the hotel,
 * then its dates), split into upcoming and past by the trip's last local date.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  selector: 'app-trips-page',
  template: `
    <div class="page trips">
      <h1>My trips</h1>
      @switch (state()) {
        @case ('loading') {
          <p role="status">Loading your trips…</p>
        }
        @case ('signed-out') {
          <p class="note">Sign in to see your trips.</p>
          <button type="button" class="btn btn-primary" (click)="signIn()">Sign in</button>
        }
        @case ('error') {
          <p class="alert alert-error" role="alert">
            We could not load your trips. Please try again shortly.
          </p>
        }
      }
      @if (state() === 'loaded') {
        @if (orders().length === 0) {
          <p>
            You have no bookings yet. <a routerLink="/">Search for a flight</a> or
            <a routerLink="/hotels">search for a hotel</a>.
          </p>
        } @else {
          <fieldset class="when">
            <legend class="visually-hidden">Show</legend>
            <div class="segmented">
              @for (option of whenOptions; track option.value) {
                <label>
                  <input
                    type="radio"
                    name="when"
                    [value]="option.value"
                    [checked]="when() === option.value"
                    (change)="when.set(option.value)"
                  />
                  {{ option.label }}
                </label>
              }
            </div>
          </fieldset>
          @if (shown().length === 0) {
            <p class="note">
              {{ when() === 'upcoming' ? 'No upcoming trips.' : 'No past trips.' }}
            </p>
          }
          <ul class="trip-list">
            @for (order of shown(); track order.orderId) {
              @let item = order.items[0];
              <li class="card trip">
                <div class="trip-main">
                  <a class="trip-title" [routerLink]="['/booking', order.orderId]">
                    @if (item?.flight?.legs?.length) {
                      @let codes = route(item!);
                      <span class="codes">{{ codes[0] }}</span>
                      <span aria-hidden="true">→</span>
                      <span class="visually-hidden"> to </span>
                      <span class="codes">{{ codes[1] }}</span>
                    } @else if (item?.hotel) {
                      {{ item!.hotel!.hotel }}
                    } @else {
                      {{ item?.product === 'Hotel' ? 'Hotel stay' : 'Flight' }}
                    }
                  </a>
                  <ul class="meta-list trip-facts">
                    @if (item && dates(item); as span) {
                      <li>{{ span }}</li>
                    }
                    @if (item?.flight?.legs?.length === 2) {
                      <li>Return</li>
                    }
                    <li>Booked {{ instantDate(order.createdAt) }}</li>
                  </ul>
                  <span
                    class="badge"
                    [class.badge-success]="
                      order.status === 'Confirmed' || order.status === 'PartiallyConfirmed'
                    "
                    >{{ statusLabel(order.status) }}</span
                  >
                </div>
                @if (order.items[0]; as item) {
                  @if (item.bookingReference) {
                    <span class="trip-reference"
                      >Reference <strong>{{ item.bookingReference }}</strong></span
                    >
                  }
                  <span class="tabular trip-price">{{ formatMoney(item.agreedPrice) }}</span>
                }
              </li>
            }
          </ul>
          @if (nextCursor()) {
            <button
              type="button"
              class="btn btn-outline"
              [disabled]="loadingMore()"
              (click)="more()"
            >
              {{ loadingMore() ? 'Loading…' : 'Show older trips' }}
            </button>
          }
        }
      }
    </div>
  `,
  styles: `
    .trips {
      display: grid;
      gap: var(--space-5);
      padding-block: var(--space-6) var(--space-8);
    }
    h1 {
      font-size: var(--text-4xl);
      font-weight: 750;
      letter-spacing: -0.015em;
    }
    .trip-list {
      display: grid;
      gap: var(--space-3);
      margin: 0;
      padding: 0;
      list-style: none;
    }
    /* A trip as a ticket row: what and its status, the reference to keep, and what it cost. */
    .trip {
      display: grid;
      grid-template-columns: minmax(0, 1fr) auto minmax(7rem, auto);
      align-items: center;
      gap: var(--space-2) var(--space-6);
      padding: var(--space-4) var(--space-5);
    }
    .trip-main {
      display: grid;
      justify-items: start;
      gap: var(--space-1);
    }
    .trip-title {
      display: inline-flex;
      align-items: baseline;
      gap: var(--space-2);
      font-size: var(--text-xl);
      font-weight: 700;
    }
    /* The itinerary as type: airport codes in condensed numerals (design-system.md). */
    .codes {
      font-size: var(--text-2xl);
      font-weight: 800;
      font-family: var(--font-numeric);
      font-stretch: var(--stretch-condensed);
      letter-spacing: 0.04em;
    }
    .trip-facts {
      font-size: var(--text-sm);
      color: var(--color-muted);
    }
    .when {
      margin: 0;
      padding: 0;
      border: 0;
    }
    .trip-reference {
      display: grid;
      grid-column: 2;
      font-size: var(--text-sm);
      color: var(--color-muted);
    }
    .trip-reference strong {
      font-size: var(--text-2xl);
      font-weight: 800;
      font-family: var(--font-numeric);
      font-stretch: var(--stretch-condensed);
      letter-spacing: 0.08em;
      color: var(--color-ink);
    }
    .trip-price {
      justify-self: end;
      grid-column: 3;
      font-size: var(--text-xl);
      font-weight: 800;
      font-family: var(--font-numeric);
      font-stretch: var(--stretch-condensed);
    }
    @media (max-width: 639.98px) {
      .trip {
        grid-template-columns: minmax(0, 1fr);
      }
      .trip-reference {
        grid-column: 1;
      }
      .trip-price {
        justify-self: start;
        grid-column: 1;
      }
    }
    .trips > .btn {
      justify-self: start;
    }
  `,
})
export class TripsPage {
  private readonly api = inject(Api);
  private readonly session = inject(CustomerSession);
  private readonly router = inject(Router);
  protected readonly formatMoney = formatMoney;
  protected readonly instantDate = instantDate;
  protected readonly statusLabel = orderStatusLabel;
  protected readonly whenOptions: readonly { value: When; label: string }[] = [
    { value: 'upcoming', label: 'Upcoming' },
    { value: 'past', label: 'Past' },
  ];
  protected readonly when = signal<When>('upcoming');
  protected readonly shown = computed(() => {
    const today = todayLocal();
    return this.orders().filter((order) => tripWhen(order, today) === this.when());
  });

  protected readonly state = signal<'loading' | 'signed-out' | 'loaded' | 'error'>('loading');
  protected readonly orders = signal<OrderResponse[]>([]);
  protected readonly nextCursor = signal<string | null>(null);

  // BUG-003: once the session is signed out, the customer's trips leave the screen (the page shows its sign-in prompt).
  private readonly clearOnSignOut = effect(() => {
    if (this.session.state().kind === 'signed-out' && this.state() !== 'signed-out') {
      this.orders.set([]);
      this.nextCursor.set(null);
      this.state.set('signed-out');
    }
  });
  protected readonly loadingMore = signal(false);

  constructor() {
    afterNextRender(() => void this.load()); // client-rendered only (ADR 0009)
  }

  /** The outbound leg's first origin and last destination, e.g. ["LHR", "JFK"]. */
  protected route(item: OrderItemResponse): [string, string] {
    const segments = item.flight!.legs[0].segments;
    return [segments[0].origin, segments[segments.length - 1].destination];
  }

  /** "Sun 14 Feb – Sun 21 Feb": departure to return, or check-in to check-out; one date for a one-way flight. */
  protected dates(item: OrderItemResponse): string | null {
    if (item.hotel) {
      return `${localDate(item.hotel.checkIn)} – ${localDate(item.hotel.checkOut)}`;
    }
    const legs = item.flight?.legs ?? [];
    if (legs.length === 0) {
      return null;
    }
    const out = localDate(legs[0].segments[0].departureLocal);
    return legs.length > 1
      ? `${out} – ${localDate(legs[legs.length - 1].segments[0].departureLocal)}`
      : out;
  }

  protected signIn(): void {
    void this.session.signIn(this.router.url);
  }

  protected async more(): Promise<void> {
    const cursor = this.nextCursor();
    if (!cursor || this.loadingMore()) {
      return;
    }
    this.loadingMore.set(true);
    try {
      await this.page(cursor);
    } catch {
      this.state.set('error');
    } finally {
      this.loadingMore.set(false);
    }
  }

  private async load(): Promise<void> {
    await this.session.load();
    if (!this.session.signedIn()) {
      this.state.set('signed-out');
      return;
    }
    try {
      await this.page();
      this.state.set('loaded');
    } catch (error) {
      this.state.set(
        error instanceof HttpErrorResponse && error.status === 401 ? 'signed-out' : 'error',
      );
    }
  }

  private async page(cursor?: string): Promise<void> {
    const page = await this.api.invoke(listMyOrders, { limit: 20, cursor });
    this.orders.update((orders) => [...orders, ...page.orders]);
    this.nextCursor.set(page.nextCursor);
  }
}

/** Today's date where the customer is, as "YYYY-MM-DD", to compare with the trip's local dates. */
function todayLocal(): string {
  const now = new Date();
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
}

/**
 * Past once the trip's last local date (the last arrival, or the check-out) is before today. A day's precision is
 * enough for a list, and an order without an itinerary stays upcoming, so nothing is hidden by mistake.
 */
export function tripWhen(order: OrderResponse, today: string): When {
  const ends = order.items.flatMap((item) => {
    if (item.hotel) return [item.hotel.checkOut.slice(0, 10)];
    const legs = item.flight?.legs ?? [];
    const last = legs.at(-1)?.segments.at(-1);
    return last ? [last.arrivalLocal.slice(0, 10)] : [];
  });
  if (ends.length === 0) return 'upcoming';
  return ends.some((end) => end >= today) ? 'upcoming' : 'past';
}
