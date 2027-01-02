import { Injectable, computed, effect, inject, signal } from '@angular/core';
import {
  Api,
  deleteWishlistItem,
  listWishlist,
  saveWishlistItem,
  type FlightOfferResponse,
  type FlightSearchRequest,
  type HotelOfferResponse,
  type HotelSearchRequest,
  type MoneyResponse,
  type WishlistItemResponse,
} from '@travel-booking/api-client';
import { CustomerSession } from '../customer-session';
import { localDate } from '../flights/flight-format';
import { problemType } from '../shared/problems';

/** A flight or room as it can be kept: what it is, the search that finds it again, and the price shown. */
export interface WishEntry {
  readonly product: 'Flight' | 'Hotel';
  readonly matchKey: string;
  readonly title: string;
  readonly detail: string;
  readonly search: string;
  readonly price: MoneyResponse;
}

const query = (values: Record<string, string | number | null | undefined>): string =>
  Object.entries(values)
    .filter(([, value]) => value !== null && value !== undefined && value !== '')
    .map(([key, value]) => `${key}=${value}`)
    .join('&');

/** The same flights at the same times in the same fare family, whichever search finds them. */
export function flightKey(offer: FlightOfferResponse, family = offer.fare.family): string {
  const flights = offer.slices.flatMap((slice) =>
    slice.segments.map((s) => `${s.flightNumber}@${s.departureLocal.slice(0, 16)}`),
  );
  return `${flights.join('+')}|${family ?? ''}`.slice(0, 200);
}

export function flightWish(offer: FlightOfferResponse, search: FlightSearchRequest): WishEntry {
  const first = offer.slices[0].segments;
  const flights = offer.slices.flatMap((slice) => slice.segments.map((s) => s.flightNumber));
  return {
    product: 'Flight',
    matchKey: flightKey(offer),
    title: `${first[0].origin} to ${first[first.length - 1].destination}`,
    detail: [
      offer.slices.map((slice) => localDate(slice.segments[0].departureLocal)).join(' – '),
      flights.join(' · '),
      ...(offer.fare.family ? [`${offer.fare.family} fare`] : []),
    ]
      .join(', ')
      .slice(0, 200),
    search: query({
      from: search.origin,
      to: search.destination,
      depart: search.departureDate,
      return: search.returnDate,
      adults: search.adults,
      children: search.children,
      infants: search.infants,
      cabin: search.cabin,
    }),
    price: offer.totalPrice,
  };
}

/** A hotel search as either page has it. */
type StaySearch = Omit<HotelSearchRequest, 'childAges'> & {
  readonly childAges?: readonly number[] | null;
};

export function hotelKey(offer: HotelOfferResponse, search: StaySearch): string {
  const { property } = offer;
  return `${property.cityCode}|${property.name}|${offer.room}|${offer.board}|${search.checkIn}|${search.checkOut}`.slice(
    0,
    200,
  );
}

export function hotelWish(offer: HotelOfferResponse, search: StaySearch): WishEntry {
  return {
    product: 'Hotel',
    matchKey: hotelKey(offer, search),
    title: offer.property.name.slice(0, 120),
    detail: `${localDate(search.checkIn!)} – ${localDate(search.checkOut!)}, ${offer.room}`.slice(
      0,
      200,
    ),
    search: query({
      city: search.destination,
      checkIn: search.checkIn,
      checkOut: search.checkOut,
      adults: search.adults,
      children: search.childAges?.join('_'),
    }),
    price: offer.totalPrice,
  };
}

/** The customer's wishlist (ADR 0062), kept by the server and read once the customer is signed in and a page needs it. */
@Injectable({ providedIn: 'root' })
export class Wishlist {
  private readonly api = inject(Api);
  private readonly session = inject(CustomerSession);
  private reading: Promise<void> | null = null;

  private readonly list = signal<readonly WishlistItemResponse[] | null>(null);
  readonly items = this.list.asReadonly();
  readonly failed = signal(false);
  /** Said to screen readers and shown as a toast after a change. */
  readonly message = signal('');
  private readonly keys = computed(() => new Set((this.list() ?? []).map(keyOf)));

  // Someone else's list never stays on the screen.
  private readonly clearOnSignOut = effect(() => {
    if (this.session.state().kind === 'signed-out') {
      this.list.set(null);
      this.reading = null;
    }
  });

  has(entry: Pick<WishEntry, 'product' | 'matchKey'>): boolean {
    return this.keys().has(keyOf(entry));
  }

  /** Reads the list once; `again` reads it afresh. */
  load(again = false): Promise<void> {
    if (!this.session.signedIn()) {
      return Promise.resolve();
    }
    if (again) {
      this.reading = null;
    }
    return (this.reading ??= this.read());
  }

  async toggle(entry: WishEntry): Promise<void> {
    await this.load();
    const saved = (this.list() ?? []).find((item) => keyOf(item) === keyOf(entry));
    try {
      if (saved) {
        await this.remove(saved);
        return;
      }
      const item = await this.api.invoke(saveWishlistItem, {
        itemId: crypto.randomUUID(),
        body: {
          product: entry.product,
          matchKey: entry.matchKey,
          title: entry.title,
          detail: entry.detail,
          search: entry.search,
          priceAmount: entry.price.amount,
          priceCurrency: entry.price.currency,
        },
      });
      this.list.update((items) => [
        item,
        ...(items ?? []).filter((other) => other.itemId !== item.itemId),
      ]);
      this.message.set(`${item.title} is on your wishlist.`);
    } catch (error) {
      this.message.set(
        problemType(error) === 'account-list-limit'
          ? 'Your wishlist is full. Remove something to add another.'
          : 'We could not change your wishlist. Please try again.',
      );
    }
  }

  async remove(item: WishlistItemResponse): Promise<void> {
    await this.api.invoke(deleteWishlistItem, { itemId: item.itemId });
    this.list.update((items) => (items ?? []).filter((other) => other.itemId !== item.itemId));
    this.message.set(`${item.title} is no longer on your wishlist.`);
  }

  private async read(): Promise<void> {
    this.failed.set(false);
    try {
      this.list.set((await this.api.invoke(listWishlist)).items);
    } catch {
      this.reading = null;
      this.failed.set(true);
    }
  }
}

function keyOf(entry: { readonly product: string; readonly matchKey: string }): string {
  return `${entry.product}:${entry.matchKey}`;
}
