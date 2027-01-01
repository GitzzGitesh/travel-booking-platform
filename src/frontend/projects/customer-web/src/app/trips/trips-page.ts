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
import { EmptyScene } from '../ui/empty-scene';
import { Reveal } from '../ui/reveal';
import { RouteLine } from '../flights/route-line';

type When = 'upcoming' | 'past';

/**
 * "My trips" (ADR 0029): the signed-in customer's own orders, newest first, a page at a time. Read-only: each opens on
 * its booking page, where a cancellation can be requested. Each trip is set as an itinerary (route codes or the hotel,
 * then its dates), split into upcoming and past by the trip's last local date.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, EmptyScene, Reveal, RouteLine],
  selector: 'app-trips-page',
  template: `
    <div class="page trips">
      <h1>My trips</h1>
      @switch (state()) {
        @case ('loading') {
          <p role="status">Loading your trips…</p>
          <ul class="trip-list" aria-hidden="true">
            @for (i of [1, 2, 3]; track i) {
              <li class="card sk-trip">
                <span class="skeleton"></span>
                <span class="skeleton"></span>
                <span class="skeleton"></span>
              </li>
            }
          </ul>
        }
        @case ('signed-out') {
          <div class="card empty-state arrive">
            <app-empty-scene />
            <p class="quote">Your next journey starts here.</p>
            <p class="note">Sign in to see your trips.</p>
            <button type="button" class="btn btn-primary" (click)="signIn()">Sign in</button>
          </div>
        }
        @case ('error') {
          <p class="alert alert-error" role="alert">
            We could not load your trips. Please try again shortly.
          </p>
        }
      }
      @if (state() === 'loaded') {
        @if (orders().length === 0) {
          <div class="card empty-state arrive">
            <app-empty-scene />
            <p class="quote">The world is wide. Where to first?</p>
            <p>
              You have no bookings yet. <a routerLink="/">Search for a flight</a> or
              <a routerLink="/hotels">search for a hotel</a>.
            </p>
          </div>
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
            <!-- CUS-17: with older pages still to load, this tab is empty only in the latest bookings. -->
            <p class="card state note">
              {{ when() === 'upcoming' ? 'No upcoming trips' : 'No past trips'
              }}{{ nextCursor() ? ' in your latest bookings' : '' }}.
            </p>
          } @else {
            <ul class="trip-list">
              @for (order of shown(); track order.orderId; let i = $index) {
                @let item = order.items[0];
                @let hotel = item?.product === 'Hotel';
                <li class="card trip lift arrive" [style.--i]="i" [appReveal]="i">
                  <div class="trip-main">
                    <div class="trip-head">
                      <!-- CUS-17: the product as an icon, and as text for screen readers. -->
                      <span class="trip-product">
                        <svg class="icon" viewBox="0 0 24 24" aria-hidden="true" focusable="false">
                          @if (hotel) {
                            <path d="M2 4v16M2 8h18a2 2 0 0 1 2 2v10M2 17h20M6 8v9" />
                          } @else {
                            <path
                              d="M17.8 19.2 16 11l3.5-3.5C21 6 21.5 4 21 3c-1-.5-3 0-4.5 1.5L13 8 4.8 6.2c-.5-.1-.9.1-1.1.5l-.3.5c-.2.5-.1 1 .3 1.3L9 12l-2 3H4l-1 1 3 2 2 3 1-1v-3l3-2 3.5 5.3c.3.4.8.5 1.3.3l.5-.2c.4-.3.6-.7.5-1.2z"
                            />
                          }
                        </svg>
                        <span class="visually-hidden">{{ hotel ? 'Hotel' : 'Flight' }}</span>
                      </span>
                      <a class="trip-title" [routerLink]="['/booking', order.orderId]">
                        @if (item?.flight?.legs?.length) {
                          @let codes = route(item!);
                          <span class="codes">{{ codes[0] }}</span>
                          <app-route-line class="trip-line" />
                          <span class="visually-hidden"> to </span>
                          <span class="codes">{{ codes[1] }}</span>
                        } @else if (item?.hotel) {
                          {{ item!.hotel!.hotel }}
                        } @else {
                          {{ item?.product === 'Hotel' ? 'Hotel stay' : 'Flight' }}
                        }
                      </a>
                    </div>
                    <ul class="meta-list trip-facts">
                      @if (item && dates(item); as span) {
                        <li>{{ span }}</li>
                      }
                      @if (item?.flight?.legs?.length === 2) {
                        <li>Return</li>
                      }
                      <li>Booked {{ instantDate(order.createdAt) }}</li>
                    </ul>
                    <div class="trip-state">
                      <span class="badge" [class]="badgeTone(order.status)">{{
                        statusLabel(order.status)
                      }}</span>
                      @if (countdown(order); as soon) {
                        <span class="soon">
                          <svg class="icon" viewBox="0 0 24 24" aria-hidden="true">
                            <path d="M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 7v5l3 2" />
                          </svg>
                          {{ soon }}
                        </span>
                      }
                    </div>
                  </div>
                  @if (order.items[0]; as item) {
                    @if (item.bookingReference) {
                      <span class="trip-reference"
                        >Reference <strong>{{ item.bookingReference }}</strong></span
                      >
                    }
                    <span class="tabular trip-price">{{ formatMoney(item.agreedPrice) }}</span>
                  }
                  <!-- What the row opens: the whole card is the link, so this only shows it. -->
                  <span class="btn btn-ghost btn-sm trip-open" aria-hidden="true">
                    Manage booking
                    <svg class="icon" viewBox="0 0 24 24"><path d="m9 18 6-6-6-6" /></svg>
                  </span>
                </li>
              }
            </ul>
          }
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
      font-size: var(--text-large-title);
      font-weight: 700;
      letter-spacing: -0.025em;
    }
    /* A tab with nothing in it: one centred card. */
    .state {
      display: grid;
      justify-items: center;
      gap: var(--space-4);
      padding: var(--space-7) var(--space-5);
      color: var(--color-muted);
      text-align: center;
    }
    .trip-list {
      display: grid;
      gap: var(--space-3);
      margin: 0;
      padding: 0;
      list-style: none;
    }
    /* A trip as a card row: what and its status, the reference to keep, and what it cost. The whole row is its link. */
    .trip {
      display: grid;
      grid-template-columns: minmax(0, 1fr) auto minmax(7rem, auto) auto;
      align-items: center;
      gap: var(--space-2) var(--space-6);
      padding: var(--space-4) var(--space-5);
    }
    .trip-main {
      display: grid;
      justify-items: start;
      gap: var(--space-1);
    }
    .trip-head {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      min-width: 0;
    }
    /* The product icon in a small round tint. */
    .trip-product {
      display: inline-grid;
      place-items: center;
      flex: none;
      width: 2rem;
      height: 2rem;
      border-radius: var(--radius-pill);
      background: var(--color-fill);
      color: var(--color-ink-2);
    }
    /* Ended without a booking: quieter than the live statuses. */
    .badge-muted {
      background: transparent;
      color: var(--color-muted);
      box-shadow: inset 0 0 0 1px var(--color-line);
    }
    .trip-title {
      display: inline-flex;
      flex-wrap: wrap;
      min-width: 0;
      align-items: baseline;
      gap: var(--space-2);
      font-size: var(--text-xl);
      font-weight: 700;
      color: var(--color-ink);
      text-decoration: none;
    }
    .trip-title::after {
      content: '';
      position: absolute;
      inset: 0;
      border-radius: inherit;
    }
    .trip-title:hover {
      color: var(--color-accent-text);
    }
    /* The itinerary as type: large bold airport codes (design-system.md). */
    .codes {
      font-size: var(--text-2xl);
      font-weight: 700;
      letter-spacing: 0.02em;
    }
    .trip-facts {
      font-size: var(--text-sm);
      color: var(--color-muted);
    }
    /* The route between its codes: dots and a plane on its way (ui/route-line.ts). */
    .trip-line {
      width: clamp(3rem, 14vw, 8rem);
      align-self: center;
    }
    /* The status in its colour, led by a dot of the same. */
    .trip .badge::before {
      content: '';
      width: 6px;
      height: 6px;
      margin-inline-end: var(--space-1);
      border-radius: 50%;
      background: currentColor;
    }
    /* Waiting for the customer: a ring opens from the dot and fades, again and again. */
    .trip .badge-attention {
      position: relative;
    }
    .trip .badge-attention::after {
      content: '';
      position: absolute;
      inset-block-start: calc(50% - 3px);
      inset-inline-start: var(--dot-at, 10px);
      width: 6px;
      height: 6px;
      border-radius: 50%;
      background: currentColor;
      animation: dot-pulse 1.8s var(--ease-out) infinite;
    }
    @keyframes dot-pulse {
      from {
        opacity: 0.6;
      }
      70%,
      to {
        opacity: 0;
        transform: scale(3.4);
      }
    }
    .trip-state {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: var(--space-2);
    }
    /* How long until it starts. */
    .soon {
      display: inline-flex;
      align-items: center;
      gap: var(--space-1);
      font-size: var(--text-footnote);
      font-weight: 600;
      color: var(--color-ink-2);
    }
    .soon .icon {
      width: 0.95rem;
      height: 0.95rem;
    }
    @media (prefers-reduced-motion: reduce) {
      .trip .badge-attention::after {
        animation: none;
        opacity: 0;
      }
    }
    .trip-open {
      grid-column: 4;
      pointer-events: none;
    }
    .trip-open .icon {
      transition: translate var(--duration-base) var(--ease-smooth);
    }
    .trip:hover .trip-open .icon {
      translate: var(--space-1) 0;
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
      overflow-wrap: anywhere;
      font-size: var(--text-xl);
      font-weight: 700;
      letter-spacing: 0.06em;
      color: var(--color-ink);
    }
    .trip-price {
      justify-self: end;
      grid-column: 3;
      font-size: var(--text-xl);
      font-weight: 700;
    }
    @media (max-width: 899.98px) {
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
      .trip-open {
        justify-self: start;
        grid-column: 1;
        margin-inline-start: calc(-1 * var(--space-4));
      }
    }
    .trips > .btn {
      justify-self: start;
    }
    /* Loading: trip-shaped cards with shimmering bars (styles.css, .skeleton). */
    .sk-trip {
      display: grid;
      grid-template-columns: minmax(0, 1fr) 7rem;
      gap: var(--space-3) var(--space-6);
      padding: var(--space-5);
    }
    .sk-trip .skeleton {
      height: 14px;
    }
    .sk-trip .skeleton:first-child {
      width: 40%;
      height: 24px;
    }
    .sk-trip .skeleton:nth-child(2) {
      grid-row: 2;
      width: 65%;
    }
    .sk-trip .skeleton:last-child {
      grid-area: 1 / 2 / 3;
      align-self: center;
      height: 24px;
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
  protected readonly badgeTone = tripBadgeTone;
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

  protected countdown(order: OrderResponse): string | null {
    return tripCountdown(order, todayLocal());
  }

  protected signIn(): void {
    this.session.openSignIn(this.router.url);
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
      this.state.set(this.session.state().kind === 'unavailable' ? 'error' : 'signed-out');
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

/**
 * The status badge's tone (CUS-17): success once booked, info while it is being confirmed, attention while it waits for the customer, muted once it ended without
 * a trip (not booked, expired or cancelled), and the plain badge otherwise.
 */
export function tripBadgeTone(status: string): string {
  switch (status) {
    case 'Confirmed':
    case 'PartiallyConfirmed':
      return 'badge-success';
    case 'Pending':
      return 'badge-info';
    case 'AwaitingPayment':
      return 'badge-attention';
    case 'Failed':
    case 'Abandoned':
    case 'Cancelled':
      return 'badge-muted';
    default:
      return '';
  }
}

/**
 * "In 11 days", from today to the trip's first local date, for a trip that is booked or still can be. Nothing for one
 * that ended without a trip, has started, or whose dates are not known.
 */
export function tripCountdown(order: OrderResponse, today: string): string | null {
  if (['Failed', 'Abandoned', 'Cancelled'].includes(order.status)) {
    return null;
  }
  const starts = order.items
    .flatMap(
      (item) => item.hotel?.checkIn ?? item.flight?.legs?.[0]?.segments[0]?.departureLocal ?? [],
    )
    .map((start) => start.slice(0, 10))
    .sort();
  if (starts.length === 0) {
    return null;
  }
  const days = Math.round((Date.parse(starts[0]) - Date.parse(today)) / 86_400_000);
  return days < 0 ? null : days === 0 ? 'Today' : days === 1 ? 'Tomorrow' : `In ${days} days`;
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
