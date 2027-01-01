import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { FlightPath } from '../ui/flight-path';
import { Reveal } from '../ui/reveal';
import { SharedPhoto } from '../ui/shared-photo';
import { landingRoutes } from './landing-routes';
import { offers, type OfferKind } from './offers';
import { photoDestinations, popularDestinations } from './popular-routes';

type OfferFilter = 'all' | Exclude<OfferKind, 'services'>;

/**
 * What the home page shows below the search before anyone searches: offers (what Ahlan Trips really offers, no invented
 * discounts), why book here, routes from Tunisia to start from (an inset-grouped list), and places to go (photo cards).
 * A route's price is only known once the airline is asked, so none is shown. On the hotels page the hotel offers show a
 * hotel room photo (never on a specific hotel's result: the supplier gives no property photos).
 */
@Component({
  selector: 'app-home-sections',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FlightPath, RouterLink, Reveal],
  template: `
    <section class="offers" aria-labelledby="offers-heading">
      <div class="section-head">
        <h2 id="offers-heading">Offers for you</h2>
        <div class="filters pill-tabs" role="group" aria-label="Show offers for">
          @for (filter of filters; track filter.id) {
            <button
              type="button"
              [attr.aria-pressed]="offerFilter() === filter.id"
              (click)="offerFilter.set(filter.id)"
            >
              {{ filter.label }}
            </button>
          }
        </div>
      </div>
      <ul class="offer-list">
        @for (offer of shownOffers(); track offer.title; let i = $index) {
          <li class="offer card lift" [appReveal]="i" appRevealPhoto=".offer-photo img">
            <div class="offer-photo">
              <img
                [src]="(product() === 'hotels' && offer.roomImage) || offer.image"
                alt=""
                width="800"
                height="560"
                loading="lazy"
                decoding="async"
              />
            </div>
            <div class="offer-body">
              <p class="offer-label">{{ offer.label }}</p>
              <h3>{{ offer.title }}</h3>
              <p class="offer-text">{{ offer.text }}</p>
              @if ('route' in offer.link) {
                <a
                  class="offer-action"
                  [routerLink]="offer.link.route"
                  [queryParams]="offer.link.query"
                  (click)="sharedPhoto.mark($event, '.offer-photo')"
                  >{{ offer.action }}<span class="visually-hidden">: {{ offer.title }}</span></a
                >
              } @else {
                <a class="offer-action" [href]="offer.link.href" target="_blank" rel="noopener"
                  >{{ offer.action
                  }}<span class="visually-hidden"> (opens the Ahlan Trips site)</span></a
                >
              }
            </div>
          </li>
        }
      </ul>
    </section>

    <section class="promises card" aria-labelledby="promises-heading">
      <h2 id="promises-heading" class="visually-hidden">Why travellers book with Ahlan Trips</h2>
      <div class="promise">
        <span class="promise-icon" aria-hidden="true">
          <svg class="icon" viewBox="0 0 24 24">
            <path d="M12 3 4 6v6c0 4.5 3.4 8.3 8 9 4.6-.7 8-4.5 8-9V6z" />
            <path d="m8.5 12 2.5 2.5 4.5-5" />
          </svg>
        </span>
        <div>
          <h3>Secure payments</h3>
          <p>
            Your card goes into the payment provider's secure form and never reaches our servers.
          </p>
        </div>
      </div>
      <div class="promise">
        <span class="promise-icon" aria-hidden="true">
          <svg class="icon" viewBox="0 0 24 24">
            <path d="M2 16l20-6-3 9-5-3-4 3 1-5z" />
          </svg>
        </span>
        <div>
          <h3>The price is checked before you pay</h3>
          <p>We confirm every fare with the airline first, and ask you if it has changed.</p>
        </div>
      </div>
      <div class="promise">
        <span class="promise-icon" aria-hidden="true">
          <svg class="icon" viewBox="0 0 24 24">
            <path d="M4 13a8 8 0 0 1 16 0" />
            <path
              d="M4 13v3a2 2 0 0 0 2 2h1v-6H6a2 2 0 0 0-2 2M20 13v3a2 2 0 0 1-2 2h-1v-6h1a2 2 0 0 1 2 2"
            />
            <path d="M17 18c0 1.7-2 3-5 3" />
          </svg>
        </span>
        <div>
          <h3>A team in Tunis you can reach</h3>
          <p>
            See every booking in <a routerLink="/trips">My trips</a>, or message our office on
            WhatsApp.
          </p>
        </div>
      </div>
    </section>

    <section aria-labelledby="routes-heading">
      <div class="section-head">
        <h2 id="routes-heading">Flights from Tunisia</h2>
        <p>Choose a route, then pick your dates.</p>
      </div>
      <ul class="board card">
        @for (destination of destinations; track destination.to.code) {
          <li>
            <a [routerLink]="['/flights', destination.slug]">
              <span class="codes" aria-hidden="true"
                >{{ destination.from[0].code }} → {{ destination.to.code }}</span
              >
              <span class="cities">
                <span class="city"
                  >{{ destination.from[0].city }} to {{ destination.to.city }}</span
                >
                @if (destination.from.length > 1) {
                  <span class="also">Also from {{ alsoFrom(destination.from) }}</span>
                }
              </span>
              <svg class="icon" viewBox="0 0 24 24" aria-hidden="true">
                <path d="m9 6 6 6-6 6" />
              </svg>
            </a>
          </li>
        }
      </ul>
    </section>

    <section aria-labelledby="destinations-heading">
      <div class="section-head">
        <h2 id="destinations-heading">Where to next</h2>
      </div>
      <app-flight-path />
      <ul class="places">
        @for (place of places; track place.to.code; let i = $index) {
          <li [appReveal]="i" appRevealPhoto=".place-photo img">
            <a
              class="lift"
              routerLink="/"
              [queryParams]="{ to: place.to.code }"
              (click)="sharedPhoto.mark($event, '.place-photo')"
            >
              <span class="place-photo">
                <img
                  [src]="place.image"
                  alt=""
                  width="640"
                  height="800"
                  loading="lazy"
                  decoding="async"
                />
              </span>
              <span class="place-name">
                {{ place.to.city }}&ngsp;<span class="code">{{ place.to.code }}</span>
              </span>
            </a>
          </li>
        }
      </ul>
    </section>
  `,
  styles: `
    :host {
      display: grid;
      gap: var(--section-gap);
    }

    h2 {
      font-size: var(--text-title);
      font-weight: 700;
      letter-spacing: -0.02em;
      line-height: 1.15;
    }

    h3 {
      font-size: var(--text-headline);
      font-weight: 600;
      line-height: 1.3;
    }

    p {
      color: var(--color-muted);
    }

    ul {
      margin: 0;
      padding: 0;
      list-style: none;
    }

    .section-head {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-2) var(--space-5);
      margin-block-end: var(--space-5);
    }

    .section-head p {
      font-size: var(--text-subhead);
    }

    /* Offers: pill filters beside the heading, then white cards with the photo on top. */
    .offers .section-head {
      justify-content: flex-start;
    }

    .offer-list {
      display: grid;
      grid-template-columns: repeat(4, minmax(0, 1fr));
      gap: var(--space-5);
    }

    .offer {
      display: grid;
      grid-template-rows: auto 1fr;
    }

    .offer-photo {
      display: block;
      overflow: hidden;
      border-radius: calc(var(--radius-card) - 1px) calc(var(--radius-card) - 1px) 0 0;
      background: var(--color-fill);
    }

    .offer-photo img {
      display: block;
      width: 100%;
      height: auto;
      aspect-ratio: 16 / 10;
      object-fit: cover;
    }

    .offer-body {
      display: grid;
      align-content: start;
      gap: var(--space-2);
      padding: var(--space-4) var(--space-5) var(--space-5);
    }

    .offer-label {
      font-size: var(--text-footnote);
      font-weight: 600;
      color: var(--color-muted);
    }

    .offer-text {
      font-size: var(--text-subhead);
    }

    /* The whole card is the action's target; the link itself names it. */
    .offer-action {
      display: inline-flex;
      align-items: center;
      gap: 2px;
      justify-self: start;
      margin-block-start: var(--space-1);
      font-size: var(--text-subhead);
      font-weight: 600;
      color: var(--color-accent-text);
      text-decoration: none;
    }

    .offer-action::after {
      content: '';
      position: absolute;
      inset: 0;
      border-radius: var(--radius-card);
    }

    /* Why book: three quiet statements on one white card, each led by a small ink line icon. */
    .promises {
      display: grid;
      grid-template-columns: repeat(3, minmax(0, 1fr));
      gap: var(--space-6);
      padding: var(--space-6);
    }

    .promise {
      display: flex;
      align-items: flex-start;
      gap: var(--space-4);
    }

    .promise-icon {
      display: grid;
      flex: none;
      place-items: center;
      padding-block-start: 2px;
      color: var(--color-ink-2);
    }

    .promise p {
      margin-block-start: var(--space-1);
      font-size: var(--text-subhead);
    }

    /* Routes from Tunisia: an inset-grouped list, rows divided by hairlines inset from the codes. */
    .board {
      display: grid;
      grid-template-columns: repeat(2, minmax(0, 1fr));
      column-gap: var(--space-6);
      padding: var(--space-2) var(--space-4);
    }

    .board li {
      position: relative;
    }

    .board li:nth-child(n + 3)::before {
      content: '';
      position: absolute;
      inset: 0 0 auto var(--space-3);
      border-block-start: 1px solid var(--color-hairline);
    }

    .board a {
      display: flex;
      align-items: center;
      gap: var(--space-4);
      min-height: 60px;
      padding: var(--space-3);
      border-radius: var(--radius-md);
      color: var(--color-ink);
      text-decoration: none;
      transition: background-color var(--duration-quick) var(--ease-out);
    }

    .board a:hover {
      background: var(--color-canvas);
    }

    .codes {
      flex: none;
      width: 7rem;
      font-size: var(--text-lg);
      font-weight: 700;
      font-variant-numeric: tabular-nums;
      white-space: nowrap;
    }

    .cities {
      display: grid;
      flex: 1;
      min-width: 0;
    }

    .city {
      font-weight: 600;
    }

    .also {
      font-size: var(--text-sm);
      color: var(--color-muted);
    }

    .board .icon {
      flex: none;
      width: 1.125rem;
      height: 1.125rem;
      color: var(--color-muted);
    }

    /* Places: tall photo cards; the city in white over a dark scrim at the foot (at least 5.7:1). */
    .places {
      display: grid;
      grid-template-columns: repeat(4, minmax(0, 1fr));
      gap: var(--space-5);
    }

    .places a {
      display: block;
      border-radius: var(--radius-card);
      color: var(--color-on-photo);
      text-decoration: none;
    }

    .place-photo {
      position: relative;
      display: block;
      overflow: hidden;
      border-radius: inherit;
      background: var(--color-fill);
    }

    .place-photo::after {
      content: '';
      position: absolute;
      inset: 0;
      background: linear-gradient(
        to top,
        rgb(0 0 0 / 0.6) 0,
        rgb(0 0 0 / 0.15) 45%,
        transparent 70%
      );
    }

    .places img {
      display: block;
      width: 100%;
      height: auto;
      aspect-ratio: 4 / 5;
      object-fit: cover;
    }

    .place-name {
      position: absolute;
      inset: auto var(--space-4) var(--space-4);
      z-index: 1;
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: var(--space-2);
      font-size: var(--text-xl);
      font-weight: 700;
      line-height: 1.2;
    }

    .place-name .code {
      padding: 2px var(--space-2);
      border-radius: var(--radius-pill);
      background: var(--color-photo-chip);
      font-size: var(--text-xs);
      font-weight: 700;
      letter-spacing: 0.04em;
    }

    @media (max-width: 1199.98px) {
      .offer-list {
        grid-template-columns: repeat(2, minmax(0, 1fr));
      }
    }

    @media (max-width: 1023.98px) {
      .board,
      .promises {
        grid-template-columns: minmax(0, 1fr);
      }

      .board li:nth-child(2)::before {
        content: '';
        position: absolute;
        inset: 0 0 auto var(--space-3);
        border-block-start: 1px solid var(--color-hairline);
      }

      .places {
        grid-template-columns: repeat(2, minmax(0, 1fr));
      }

      .promises {
        gap: var(--space-5);
      }
    }

    @media (max-width: 639.98px) {
      .offer-list {
        grid-template-columns: minmax(0, 1fr);
      }

      .promises {
        padding: var(--space-5);
      }

      .board {
        padding-inline: var(--space-2);
      }

      .codes {
        width: 5.5rem;
        font-size: var(--text-base);
      }

      .places {
        gap: var(--space-3);
      }

      .place-name {
        inset: auto var(--space-3) var(--space-3);
        font-size: var(--text-lg);
      }
    }
  `,
})
export class HomeSections {
  /** The search page these sections sit under. */
  readonly product = input<'flights' | 'hotels'>('flights');

  /** Hands a card's photo to the search page it opens (a view transition; presentation only). */
  protected readonly sharedPhoto = inject(SharedPhoto);

  /** Each route's own page (CUS-25), so the routes are linked, not only searched. */
  protected readonly destinations = popularDestinations.map((destination) => ({
    ...destination,
    slug: landingRoutes.find((r) => r.from === destination.from[0] && r.to === destination.to)!
      .slug,
  }));
  protected readonly places = photoDestinations;

  protected readonly filters: readonly { id: OfferFilter; label: string }[] = [
    { id: 'all', label: 'All offers' },
    { id: 'flights', label: 'Flights' },
    { id: 'hotels', label: 'Hotels' },
  ];
  protected readonly offerFilter = signal<OfferFilter>('all');
  protected readonly shownOffers = computed(() => {
    const filter = this.offerFilter();
    return filter === 'all' ? offers : offers.filter((offer) => offer.kind === filter);
  });

  protected alsoFrom(from: readonly { city: string }[]): string {
    return from
      .slice(1)
      .map((airport) => airport.city)
      .join(', ');
  }
}
