import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  Api,
  searchFlights,
  searchHotels,
  type CabinClass,
  type MoneyResponse,
  type WishlistItemResponse,
} from '@travel-booking/api-client';
import { fareOptions } from '../flights/fare-terms';
import { formatMoney, instantDate } from '../flights/flight-format';
import { localToday } from '../shared/offer-search';
import { EmptyScene } from '../ui/empty-scene';
import { Icon } from '../ui/icon';
import { AccountShell } from './account-shell';
import { Wishlist, flightKey, hotelKey } from './wishlist';

/** Today's price for a saved item: not asked yet, being looked up, found, no longer sold, or not known. */
type Now =
  | { readonly kind: 'ask' | 'checking' | 'gone' | 'failed' | 'past' }
  | { readonly kind: 'price'; readonly price: MoneyResponse; readonly change: -1 | 0 | 1 };

/** How many items are looked up when the page opens; each look-up is a search, so the rest wait for a button. */
const checkedOnOpening = 3;

const photos: Record<string, string> = {
  CMN: '/images/destinations/casablanca.webp',
  DXB: '/images/destinations/dubai.webp',
  IST: '/images/destinations/istanbul.webp',
  CDG: '/images/destinations/paris.webp',
  PAR: '/images/destinations/paris.webp',
  ORY: '/images/destinations/paris.webp',
  TUN: '/images/offers/tunis-medina.webp',
};

/** The wishlist (ADR 0062): saved flights and rooms, the price then and now, and the way back to book them. */
@Component({
  selector: 'app-wishlist-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AccountShell, EmptyScene, Icon, RouterLink],
  template: `
    <app-account-shell
      heading="Wishlist"
      invitation="Sign in to keep the trips you like."
      [state]="state()"
      (retry)="load()"
    >
      @if (items().length === 0) {
        <div class="card empty-state arrive">
          <app-empty-scene />
          <p class="quote">Nothing saved yet.</p>
          <p>Press the heart on a flight or a hotel room to keep it here.</p>
          <p class="links">
            <a class="btn btn-primary" routerLink="/">Search for a flight</a>
            <a class="btn btn-outline" routerLink="/hotels">Search for a hotel</a>
          </p>
        </div>
      } @else {
        <p class="note">
          Prices change until you book. “Now” is today’s price for the same flight or room.
        </p>
        <ul class="wishes">
          @for (item of items(); track item.itemId; let i = $index) {
            @let now = nowOf(item);
            <li class="card arrive" [style.--i]="i">
              <div class="picture">
                <img [src]="photo(item)" alt="" loading="lazy" />
                <span class="badge"
                  ><app-icon [name]="item.product === 'Hotel' ? 'bed' : 'plane'" />{{
                    item.product
                  }}</span
                >
              </div>
              <div class="what">
                <h2>{{ item.title }}</h2>
                <p>{{ item.detail }}</p>
                <p class="note">Saved on {{ instantDate(item.savedAt) }}</p>
              </div>
              <dl>
                <div>
                  <dt class="cap">When saved</dt>
                  <dd>{{ formatMoney(item.price) }}</dd>
                </div>
                <div aria-live="polite">
                  <dt class="cap">Now</dt>
                  <dd>
                    @switch (now.kind) {
                      @case ('price') {
                        <strong>{{ formatMoney($any(now).price) }}</strong>
                        @if ($any(now).change < 0) {
                          <span class="badge badge-success">Lower</span>
                        } @else if ($any(now).change > 0) {
                          <span class="badge">Higher</span>
                        } @else {
                          <span class="note">Same price</span>
                        }
                      }
                      @case ('checking') {
                        Checking…
                      }
                      @case ('gone') {
                        Not offered any more
                      }
                      @case ('past') {
                        The date has passed
                      }
                      @default {
                        @if (now.kind === 'failed') {
                          <span>We could not check.</span>
                        }
                        <button type="button" class="btn btn-ghost btn-sm" (click)="check(item)">
                          Check the price<span class="visually-hidden"> of {{ item.title }}</span>
                        </button>
                      }
                    }
                  </dd>
                </div>
              </dl>
              <div class="act">
                <button type="button" class="btn btn-ghost btn-sm" (click)="remove(item)">
                  Remove<span class="visually-hidden"> {{ item.title }}</span>
                </button>
                @if (now.kind !== 'past') {
                  <a
                    class="btn btn-primary btn-sm"
                    [routerLink]="item.product === 'Hotel' ? '/hotels' : '/'"
                    [queryParams]="params(item)"
                    >Book now<span class="visually-hidden"> {{ item.title }}</span></a
                  >
                }
              </div>
            </li>
          }
        </ul>
      }
      <p class="visually-hidden" role="status">{{ said() }}</p>
    </app-account-shell>
  `,
  styles: `
    .links {
      display: flex;
      flex-wrap: wrap;
      justify-content: center;
      gap: var(--space-3);
    }
    .note {
      color: var(--color-muted);
      font-size: var(--text-footnote);
    }
    .wishes {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(min(100%, 18rem), 1fr));
      gap: var(--space-4);
      margin: 0;
      padding: 0;
      list-style: none;
    }
    li {
      display: grid;
      grid-template-rows: auto 1fr auto auto;
      overflow: hidden;
    }
    .picture {
      position: relative;
      aspect-ratio: 16 / 8;
      background: var(--color-brand-soft);
    }
    .picture img {
      width: 100%;
      height: 100%;
      object-fit: cover;
    }
    .picture .badge {
      position: absolute;
      inset: var(--space-3) auto auto var(--space-3);
      gap: var(--space-1);
      background: var(--color-surface);
      color: var(--color-accent-text);
    }
    .what {
      display: grid;
      align-content: start;
      gap: var(--space-1);
      padding: var(--space-4) var(--space-5);
      overflow-wrap: anywhere;
    }
    h2 {
      font-size: var(--text-title);
      font-weight: 700;
    }
    /* The stub under the perforation, as on a boarding pass. */
    dl {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: var(--space-4);
      margin: 0 var(--space-5);
      padding-block: var(--space-3);
      border-block: 1px dashed var(--color-line-strong);
    }
    dd {
      display: grid;
      justify-items: start;
      gap: var(--space-1);
      margin: var(--space-1) 0 0;
    }
    dd .btn {
      padding-inline: 0;
      text-align: start;
    }
    .act {
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: var(--space-3) var(--space-5) var(--space-4);
    }
  `,
})
export class WishlistPage {
  private readonly api = inject(Api);
  private readonly wishlist = inject(Wishlist);
  protected readonly formatMoney = formatMoney;
  protected readonly instantDate = instantDate;

  protected readonly items = computed(() => this.wishlist.items() ?? []);
  protected readonly state = computed(() =>
    this.wishlist.failed() ? 'error' : this.wishlist.items() ? 'ready' : 'loading',
  );
  protected readonly said = signal('');
  private readonly prices = signal<ReadonlyMap<string, Now>>(new Map());

  private readonly forget = effect(() => {
    if (!this.wishlist.items()) {
      this.prices.set(new Map());
    }
  });

  protected async load(): Promise<void> {
    await this.wishlist.load(true);
    for (const item of this.items().slice(0, checkedOnOpening)) {
      if (this.nowOf(item).kind === 'ask') {
        await this.check(item);
      }
    }
  }

  protected params(item: WishlistItemResponse): Record<string, string> {
    return Object.fromEntries(new URLSearchParams(item.search));
  }

  protected photo(item: WishlistItemResponse): string {
    const params = this.params(item);
    return item.product === 'Hotel'
      ? '/images/hotels/room-2.webp'
      : (photos[params['to']] ?? '/images/offers/aircraft-wing.webp');
  }

  protected nowOf(item: WishlistItemResponse): Now {
    const starts = this.params(item)['depart'] ?? this.params(item)['checkIn'];
    return starts < localToday()
      ? { kind: 'past' }
      : (this.prices().get(item.itemId) ?? { kind: 'ask' });
  }

  /** Searches again as when it was saved, and finds the same flight or room in the answer. */
  protected async check(item: WishlistItemResponse): Promise<void> {
    this.set(item, { kind: 'checking' });
    try {
      const price =
        item.product === 'Hotel' ? await this.hotelPrice(item) : await this.flightPrice(item);
      this.set(
        item,
        !price
          ? { kind: 'gone' }
          : {
              kind: 'price',
              price,
              change:
                price.currency === item.price.currency
                  ? (Math.sign(Number(price.amount) - Number(item.price.amount)) as -1 | 0 | 1)
                  : 0,
            },
      );
    } catch {
      this.set(item, { kind: 'failed' });
    }
  }

  protected async remove(item: WishlistItemResponse): Promise<void> {
    try {
      await this.wishlist.remove(item);
      this.said.set(`${item.title} is removed.`);
    } catch {
      this.said.set('We could not remove it. Please try again.');
    }
  }

  private async flightPrice(item: WishlistItemResponse): Promise<MoneyResponse | null> {
    const search = this.params(item);
    const { offers } = await this.api.invoke(searchFlights, {
      body: {
        origin: search['from'],
        destination: search['to'],
        departureDate: search['depart'],
        returnDate: search['return'] ?? null,
        adults: Number(search['adults'] ?? 1),
        children: Number(search['children'] ?? 0),
        infants: Number(search['infants'] ?? 0),
        cabin: (search['cabin'] ?? 'Economy') as CabinClass,
      },
    });
    for (const offer of offers) {
      const option = fareOptions(offer).find(
        (o) => flightKey(offer, o.fare.family) === item.matchKey,
      );
      if (option) {
        return option.totalPrice;
      }
    }
    return null;
  }

  private async hotelPrice(item: WishlistItemResponse): Promise<MoneyResponse | null> {
    const search = this.params(item);
    const body = {
      destination: search['city'],
      checkIn: search['checkIn'],
      checkOut: search['checkOut'],
      adults: Number(search['adults'] ?? 2),
      childAges: search['children'] ? search['children'].split('_').map(Number) : [],
    };
    const { offers } = await this.api.invoke(searchHotels, { body });
    return offers.find((offer) => hotelKey(offer, body) === item.matchKey)?.totalPrice ?? null;
  }

  private set(item: WishlistItemResponse, now: Now): void {
    this.prices.update((prices) => new Map(prices).set(item.itemId, now));
  }
}
