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
import { formatMoney, instantDate, localDate, localTime } from '../flights/flight-format';
import { orderStatusLabel } from '../booking/order-status';
import { AccountNav } from '../account/account-shell';
import { EmptyScene } from '../ui/empty-scene';
import { Icon, type IconName } from '../ui/icon';
import { PageBand } from '../ui/page-band';
import { Reveal } from '../ui/reveal';
import { RouteLine } from '../flights/route-line';

type When = 'upcoming' | 'past';
/** The page's tabs; "past" is shown as Completed. */
type Tab = When | 'cancelled';

/**
 * "My trips" (ADR 0029): the signed-in customer's own orders, newest first, a page at a time. Read-only: each opens on
 * its booking page, where a cancellation can be requested. Each trip is set as an itinerary (route codes or the hotel,
 * then its dates), split into upcoming, cancelled and completed (past its last local date).
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, AccountNav, EmptyScene, Icon, PageBand, Reveal, RouteLine],
  selector: 'app-trips-page',
  template: `
    <app-page-band heading="My trips" [crumbs]="[{ label: 'My account', path: '/account' }]" />
    <div class="page trips">
      <app-account-nav />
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
            <p class="quote">Your suitcase is ready. Where to first?</p>
            <p>You have no bookings yet. Once you book, your trips are kept here.</p>
            <p class="empty-actions">
              <a class="btn btn-primary" routerLink="/">Search for a flight</a>
              <a class="btn btn-outline" routerLink="/hotels">Search for a hotel</a>
            </p>
          </div>
        } @else {
          <fieldset class="when">
            <legend class="visually-hidden">Show</legend>
            <div class="tabs" [style.--at]="whenIndex()">
              @for (option of whenOptions; track option.value) {
                <label>
                  <input
                    type="radio"
                    name="when"
                    [value]="option.value"
                    [checked]="when() === option.value"
                    (change)="when.set(option.value)"
                  />
                  <app-icon [name]="option.icon" />
                  {{ option.label }}
                </label>
              }
            </div>
          </fieldset>
          @if (shown().length === 0) {
            <!-- CUS-17: with older pages still to load, this tab is empty only in the latest bookings. -->
            <p class="card state note">
              <app-empty-scene />
              No {{ emptyWords[when()] }} trips{{ nextCursor() ? ' in your latest bookings' : '' }}.
            </p>
          } @else {
            <ul class="trip-list">
              @for (order of shown(); track order.orderId; let i = $index) {
                @let item = order.items[0];
                @let hotel = item?.product === 'Hotel';
                <li class="card trip lift arrive" [style.--i]="i" [appReveal]="i">
                  <div class="trip-head">
                    <!-- CUS-17: the product as an icon, and as text for screen readers. -->
                    <span class="trip-product tile-icon">
                      <app-icon [name]="hotel ? 'bed' : 'plane'" />
                      <span class="visually-hidden">{{ hotel ? 'Hotel' : 'Flight' }}</span>
                    </span>
                    <div class="trip-name">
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
                      <ul class="meta-list trip-facts">
                        @if (item && !oneWay(item) && dates(item); as span) {
                          <li>{{ span }}</li>
                        }
                        @if (item?.flight?.legs?.length === 2) {
                          <li>Return</li>
                        }
                        @if (item?.bookingReference) {
                          <li class="trip-reference">
                            Reference <strong>{{ item!.bookingReference }}</strong>
                          </li>
                        }
                      </ul>
                    </div>
                    <div class="trip-state">
                      <span class="badge" [class]="badgeTone(order.status)">{{
                        statusLabel(order.status)
                      }}</span>
                      @if (countdown(order); as soon) {
                        <span class="soon"><app-icon name="clock" />{{ soon }}</span>
                      }
                    </div>
                  </div>
                  @if (item && ends(item); as ends) {
                    <dl class="ends">
                      @for (end of ends; track end.label) {
                        <div>
                          <dt class="cap">{{ end.label }}</dt>
                          <dd>
                            <strong>{{ end.main }}</strong>
                            @if (end.more) {
                              <span>{{ end.more }}</span>
                            }
                          </dd>
                        </div>
                      }
                    </dl>
                  }
                  <div class="trip-foot">
                    @if (item) {
                      <span class="price-figure trip-price">{{
                        formatMoney(item.agreedPrice)
                      }}</span>
                    }
                    <span class="booked">Booked {{ instantDate(order.createdAt) }}</span>
                    @if (order.status === 'Confirmed' || order.status === 'PartiallyConfirmed') {
                      <a
                        class="trip-papers"
                        [routerLink]="['/booking', order.orderId, 'itinerary']"
                      >
                        <app-icon name="download" />Itinerary and PDF<span class="visually-hidden">
                          for {{ item?.bookingReference ?? 'this trip' }}</span
                        >
                      </a>
                    }
                    <!-- What the card opens: the whole card is the link, so this only shows it. -->
                    <span class="btn btn-primary btn-sm trip-open" aria-hidden="true">
                      {{
                        order.status === 'AwaitingPayment' ? 'Complete booking' : 'View and manage'
                      }}
                      <svg class="icon" viewBox="0 0 24 24"><path d="m9 18 6-6-6-6" /></svg>
                    </span>
                  </div>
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
      padding-block: var(--space-5) var(--space-8);
    }
    .empty-actions {
      display: flex;
      flex-wrap: wrap;
      justify-content: center;
      gap: var(--space-3);
      margin-block-start: var(--space-2);
    }
    /* A tab with nothing in it: one centred card. */
    .state {
      display: grid;
      justify-items: center;
      padding: var(--space-7) var(--space-5);
      text-align: center;
    }
    .when {
      margin: 0;
      padding: 0 var(--space-3);
      border: 1px solid var(--color-hairline);
      border-radius: var(--radius-card);
      background: var(--color-surface);
      box-shadow: var(--shadow-card);
    }
    /* The tabs: an icon and a word each, and one orange line that slides under the chosen one. */
    .tabs {
      position: relative;
      display: grid;
      grid-template-columns: repeat(3, minmax(0, 1fr));
      max-width: 27rem;
    }
    .tabs::after {
      content: '';
      position: absolute;
      inset: auto auto 0 0;
      width: calc(100% / 3);
      height: 3px;
      border-radius: 3px 3px 0 0;
      background: var(--color-brand);
      transform: translateX(calc(var(--at) * 100%));
      transition: transform var(--duration-toggle) var(--ease-smooth);
    }
    :host-context([dir='rtl']) .tabs::after {
      inset-inline: 0 auto;
      transform: translateX(calc(var(--at) * -100%));
    }
    .tabs label {
      position: relative;
      display: flex;
      align-items: center;
      justify-content: center;
      gap: var(--space-2);
      min-height: 48px;
      border-radius: 12px 12px 0 0;
      font-weight: 600;
      color: var(--color-muted);
      cursor: pointer;
      transition:
        color var(--duration-quick) var(--ease-out),
        background-color var(--duration-quick) var(--ease-out);
    }
    .tabs label:hover {
      background: #fff4ec;
    }
    .tabs label:has(:checked) {
      color: var(--color-accent-text);
    }
    .tabs label:has(:focus-visible) {
      outline: 2px solid var(--color-focus);
      outline-offset: -2px;
    }
    .tabs input {
      position: absolute;
      inset: 0;
      margin: 0;
      opacity: 0;
      cursor: pointer;
    }
    .trip-list {
      display: grid;
      gap: var(--space-4);
      margin: 0;
      padding: 0;
      list-style: none;
    }
    /* A trip: what and its status, then from and to, then its price and what to do. The whole card is its link. */
    .trip {
      display: grid;
    }
    .trip-head {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: var(--space-3);
      padding: var(--space-4) var(--space-5);
    }
    .trip-name {
      display: grid;
      flex: 1 1 14rem;
      min-width: 0;
    }
    /* Ended without a booking: quieter than the live statuses. */
    .badge-muted {
      background: transparent;
      color: var(--color-muted);
      box-shadow: inset 0 0 0 1px var(--color-line-strong);
    }
    .trip-title {
      display: inline-flex;
      flex-wrap: wrap;
      align-items: center;
      justify-self: start;
      gap: var(--space-2);
      font-size: var(--text-title);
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
    .codes {
      letter-spacing: 0.02em;
    }
    .trip-facts {
      font-size: var(--text-footnote);
      color: var(--color-label);
    }
    .trip-reference strong {
      overflow-wrap: anywhere;
      font-weight: 600;
      letter-spacing: 0.04em;
    }
    /* The route between its codes: dots and a plane on its way (ui/route-line.ts). */
    .trip-line {
      width: clamp(3rem, 12vw, 6rem);
    }
    .ends {
      display: grid;
      grid-template-columns: 1fr 1fr;
      margin: 0 var(--space-5);
      border-block: 1px solid var(--color-hairline);
    }
    .ends > div {
      padding-block: var(--space-3);
    }
    .ends > div + div {
      padding-inline-start: var(--space-5);
      border-inline-start: 1px solid var(--color-hairline);
    }
    .ends dd {
      display: grid;
      margin: var(--space-1) 0 0;
      color: var(--color-muted);
    }
    .ends strong {
      font-size: var(--text-headline);
      font-weight: 600;
      color: var(--color-ink);
    }
    .trip-foot {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: var(--space-2) var(--space-4);
      padding: var(--space-3) var(--space-5) var(--space-4);
    }
    .booked {
      margin-inline-end: auto;
      font-size: var(--text-footnote);
      color: var(--color-label);
    }
    .trip-papers {
      position: relative;
      z-index: 1;
      display: inline-flex;
      align-items: center;
      gap: var(--space-2);
      min-height: var(--tap);
      font-weight: 600;
      text-decoration: none;
    }
    .trip-papers:hover {
      text-decoration: underline;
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
      padding: 2px var(--space-2);
      border-radius: var(--radius-pill);
      background: var(--color-brand-soft);
      font-size: 0.75rem;
      font-weight: 600;
      color: var(--color-accent-text);
    }
    @media (prefers-reduced-motion: reduce) {
      .trip .badge-attention::after {
        animation: none;
        opacity: 0;
      }
    }
    .trip-open {
      pointer-events: none;
    }
    .trip-open .icon {
      transition: translate var(--duration-base) var(--ease-smooth);
    }
    .trip:hover .trip-open .icon {
      translate: var(--space-1) 0;
    }
    @media (max-width: 639.98px) {
      .trip-head,
      .trip-foot {
        padding-inline: var(--space-4);
      }
      .ends {
        margin-inline: var(--space-4);
      }
      .trip-state {
        flex-basis: 100%;
      }
      .trip-open {
        flex: 1;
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
  protected readonly whenOptions: readonly { value: Tab; label: string; icon: IconName }[] = [
    { value: 'upcoming', label: 'Upcoming', icon: 'takeoff' },
    { value: 'cancelled', label: 'Cancelled', icon: 'cancel' },
    { value: 'past', label: 'Completed', icon: 'check' },
  ];
  protected readonly emptyWords: Record<Tab, string> = {
    upcoming: 'upcoming',
    cancelled: 'cancelled',
    past: 'completed',
  };
  protected readonly whenIndex = computed(() =>
    this.whenOptions.findIndex((option) => option.value === this.when()),
  );
  protected readonly when = signal<Tab>('upcoming');
  protected readonly shown = computed(() => {
    const today = todayLocal();
    return this.orders().filter((order) => tripTab(order, today) === this.when());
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

  /** One flight on one date, which the card's columns already show. */
  protected oneWay(item: OrderItemResponse): boolean {
    return item.flight?.legs?.length === 1;
  }

  /** The card's two columns: where and when the outbound flight leaves and lands, or the stay's two dates. */
  protected ends(item: OrderItemResponse): { label: string; main: string; more: string }[] | null {
    if (item.hotel) {
      const { checkIn, checkOut, nights, room } = item.hotel;
      return [
        { label: 'Check-in', main: localDate(checkIn), more: room },
        {
          label: 'Check-out',
          main: localDate(checkOut),
          more: `${nights} ${nights === 1 ? 'night' : 'nights'}`,
        },
      ];
    }
    const segments = item.flight?.legs?.[0]?.segments;
    if (!segments?.length) {
      return null;
    }
    const [first, last] = [segments[0], segments[segments.length - 1]];
    return [
      {
        label: 'From',
        main: `${first.origin} ${localTime(first.departureLocal)}`,
        more: localDate(first.departureLocal),
      },
      {
        label: 'To',
        main: `${last.destination} ${localTime(last.arrivalLocal)}`,
        more: localDate(last.arrivalLocal),
      },
    ];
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

/** The tab a trip is under: cancelled also holds what ended without a booking (not booked, expired), as its badge says. */
export function tripTab(order: OrderResponse, today: string): Tab {
  return ['Cancelled', 'Failed', 'Abandoned'].includes(order.status)
    ? 'cancelled'
    : tripWhen(order, today);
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
