import { ChangeDetectionStrategy, Component, computed, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { offers, type OfferKind } from './offers';
import { photoDestinations, popularDestinations } from './popular-routes';

type OfferFilter = 'all' | Exclude<OfferKind, 'services'>;

/**
 * What the home page shows below the search before anyone searches: offers (what Ahlan Trips really offers, no invented
 * discounts), why book here, routes from Tunisia to start from (a departure board), and places to go (photographs). A
 * route's price is only known once the airline is asked, so none is shown.
 */
@Component({
  selector: 'app-home-sections',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <section class="panel offers" aria-labelledby="offers-heading">
      <div class="section-head">
        <h2 id="offers-heading">Offers for you</h2>
        <div class="filters" role="group" aria-label="Show offers for">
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
        @for (offer of shownOffers(); track offer.title) {
          <li class="offer">
            <div class="offer-photo">
              <img [src]="offer.image" alt="" width="800" height="520" loading="lazy" />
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

    <section class="panel promises" aria-labelledby="promises-heading">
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
        <h2 id="routes-heading">Popular flights from Tunisia</h2>
        <p>Choose a route, then pick your dates.</p>
      </div>
      <ul class="board">
        @for (destination of destinations; track destination.to.code) {
          <li>
            <a
              routerLink="/"
              [queryParams]="{ from: destination.from[0].code, to: destination.to.code }"
            >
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
                <path d="M5 12h14M13 6l6 6-6 6" />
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
      <ul class="places">
        @for (place of places; track place.to.code) {
          <li>
            <a routerLink="/" [queryParams]="{ to: place.to.code }">
              <span class="place-photo">
                <img [src]="place.image" alt="" width="640" height="800" loading="lazy" />
              </span>
              <span class="place-name">
                {{ place.to.city }} <span class="code">{{ place.to.code }}</span>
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
      gap: var(--space-8);
    }

    h2 {
      font-family: var(--font-display);
      font-size: var(--text-3xl);
      font-weight: 400;
      line-height: 1.15;
    }

    h3 {
      font-size: var(--text-base);
      font-weight: 700;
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
      font-size: var(--text-sm);
    }

    /* A flat white panel on the canvas: only the search pass floats. */
    .panel {
      padding: var(--space-6);
      border: 1px solid var(--color-line);
      border-radius: var(--radius-lg);
      background: var(--color-surface);
    }

    /* Offers: a filter row beside the heading, then cards with a photo beside the words. */
    .offers .section-head {
      justify-content: flex-start;
    }

    .filters {
      display: flex;
      gap: var(--space-1);
      border-block-end: 1px solid var(--color-line);
    }

    .filters button {
      min-height: var(--tap);
      padding: 0 var(--space-3);
      border: 0;
      border-block-end: 3px solid transparent;
      background: none;
      color: var(--color-muted);
      font: inherit;
      font-size: var(--text-sm);
      font-weight: 600;
      cursor: pointer;
      transition:
        color var(--duration-quick) var(--ease-out),
        border-color var(--duration-quick) var(--ease-out);
    }

    .filters button:hover {
      color: var(--color-ink);
    }

    .filters button[aria-pressed='true'] {
      border-block-end-color: var(--color-brand);
      color: var(--color-accent-text);
      font-weight: 700;
    }

    .offer-list {
      display: grid;
      grid-template-columns: repeat(2, minmax(0, 1fr));
      gap: var(--space-5);
    }

    .offer {
      position: relative;
      display: grid;
      grid-template-columns: 10rem minmax(0, 1fr);
      gap: var(--space-4);
      padding: var(--space-3);
      border: 1px solid var(--color-line);
      border-radius: var(--radius-lg);
      background: var(--color-surface);
      transition: border-color var(--duration-base) var(--ease-out);
    }

    .offer:hover {
      border-color: var(--color-brand);
    }

    .offer-photo,
    .place-photo {
      display: block;
      overflow: hidden;
      border-radius: var(--radius-md);
      background: var(--color-line);
    }

    .offer-photo img {
      display: block;
      width: 100%;
      height: 100%;
      min-height: 9rem;
      object-fit: cover;
      transition: transform var(--duration-enter) var(--ease-out);
    }

    .offer:hover .offer-photo img,
    .places a:hover img {
      transform: scale(1.05);
    }

    .offer-body {
      display: grid;
      align-content: start;
      gap: var(--space-2);
      padding-block: var(--space-1);
    }

    .offer-label {
      font-size: var(--text-xs);
      font-weight: 700;
      letter-spacing: 0.08em;
      text-transform: uppercase;
      color: var(--color-accent-text);
    }

    .offer-text {
      font-size: var(--text-sm);
    }

    /* The whole card is the action's target; the link itself names it. */
    .offer-action {
      justify-self: start;
      margin-block-start: var(--space-1);
      font-size: var(--text-sm);
      font-weight: 700;
      color: var(--color-accent-text);
      text-decoration: none;
    }

    .offer-action::after {
      content: '';
      position: absolute;
      inset: 0;
      border-radius: var(--radius-lg);
    }

    .offer:hover .offer-action {
      text-decoration: underline;
    }

    /* Why book: three statements in one white strip, each with its icon. */
    .promises {
      display: grid;
      grid-template-columns: repeat(3, minmax(0, 1fr));
      gap: var(--space-6);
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
      width: 3rem;
      height: 3rem;
      border-radius: var(--radius-pill);
      background: var(--color-brand-soft);
      color: var(--color-accent-text);
    }

    .promise-icon .icon {
      width: 1.5rem;
      height: 1.5rem;
    }

    .promise p {
      margin-block-start: var(--space-1);
      font-size: var(--text-sm);
    }

    /* The departure board: routes as type, two columns of rows on one white surface. */
    .board {
      display: grid;
      grid-template-columns: repeat(2, minmax(0, 1fr));
      column-gap: var(--space-6);
      padding: var(--space-2) var(--space-5);
      border: 1px solid var(--color-line);
      border-radius: var(--radius-lg);
      background: var(--color-surface);
    }

    .board li {
      border-block-end: 1px solid var(--color-line);
    }

    .board li:nth-last-child(-n + 2) {
      border-block-end: 0;
    }

    .board a {
      display: flex;
      align-items: center;
      gap: var(--space-4);
      min-height: 4rem;
      padding: var(--space-3) var(--space-2);
      border-radius: var(--radius-sm);
      color: var(--color-ink);
      text-decoration: none;
      transition: background-color var(--duration-quick) var(--ease-out);
    }

    .board a:hover {
      background: var(--color-brand-soft);
    }

    .board a:hover .city {
      color: var(--color-accent-text);
    }

    .codes {
      flex: none;
      width: 7.5rem;
      font-family: var(--font-numeric);
      font-size: var(--text-xl);
      font-weight: 800;
      font-stretch: var(--stretch-condensed);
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
      width: 1.25rem;
      height: 1.25rem;
      color: var(--color-accent-text);
      transition: transform var(--duration-quick) var(--ease-out);
    }

    .board a:hover .icon {
      transform: translateX(3px);
    }

    /* Places: photographs in a row of tall cards; the city and its code below each. */
    .places {
      display: grid;
      grid-template-columns: repeat(4, minmax(0, 1fr));
      gap: var(--space-5);
    }

    .places a {
      display: grid;
      gap: var(--space-3);
      color: var(--color-ink);
      text-decoration: none;
    }

    .place-photo {
      border-radius: var(--radius-lg);
    }

    .places img {
      display: block;
      width: 100%;
      height: auto;
      aspect-ratio: 4 / 5;
      object-fit: cover;
      transition: transform var(--duration-enter) var(--ease-out);
    }

    .places a:hover .place-name {
      color: var(--color-accent-text);
    }

    .place-name {
      font-size: var(--text-lg);
      font-weight: 700;
    }

    .place-name .code {
      font-family: var(--font-numeric);
      font-weight: 800;
      font-stretch: var(--stretch-condensed);
      color: var(--color-accent-text);
    }

    @media (max-width: 1023.98px) {
      .offer-list,
      .board {
        grid-template-columns: minmax(0, 1fr);
      }

      .board li:nth-last-child(2) {
        border-block-end: 1px solid var(--color-line);
      }

      .places {
        grid-template-columns: repeat(2, minmax(0, 1fr));
      }

      .promises {
        grid-template-columns: minmax(0, 1fr);
        gap: var(--space-5);
      }
    }

    @media (max-width: 639.98px) {
      :host {
        gap: var(--space-7);
      }

      h2 {
        font-size: var(--text-2xl);
      }

      .panel {
        padding: var(--space-4);
      }

      .offer {
        grid-template-columns: 6.5rem minmax(0, 1fr);
      }

      .offer-photo img {
        min-height: 7rem;
      }

      .board {
        padding-inline: var(--space-3);
      }

      .codes {
        width: 6rem;
        font-size: var(--text-lg);
      }

      .places {
        gap: var(--space-3);
      }

      .place-name {
        font-size: var(--text-base);
      }
    }
  `,
})
export class HomeSections {
  protected readonly destinations = popularDestinations;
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
