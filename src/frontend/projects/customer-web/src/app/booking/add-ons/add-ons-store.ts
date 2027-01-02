import { DestroyRef, Injectable, computed, inject, signal } from '@angular/core';
import {
  Api,
  listFlightAddOns,
  quoteFlightAddOns,
  type FlightAddOnChoicesRequest,
  type FlightAddOnQuoteResponse,
  type FlightAddOnsResponse,
  type FlightLegResponse,
  type TravellerType,
} from '@travel-booking/api-client';

export interface AddOnTraveller {
  readonly name: string;
  readonly type: TravellerType;
}

export interface ChosenSeat {
  readonly row: number;
  readonly column: string;
}

/** What is chosen, by flight (or journey) and traveller index. Nothing here carries a price: the server prices it. */
interface Choices {
  readonly seats: Readonly<Record<string, ChosenSeat>>;
  readonly meals: Readonly<Record<string, Readonly<Record<string, number>>>>;
  readonly bags: Readonly<Record<string, string>>;
  /** Null until the customer answers: insurance is never chosen for them. */
  readonly insurance: boolean | null;
}

const nothing: Choices = { seats: {}, meals: {}, bags: {}, insurance: null };
const key = (flight: number, traveller: number) => `${flight}-${traveller}`;

/** A pause after the last click before the choices are priced, so a run of clicks is one request. */
const quoteAfter = 250;

/**
 * The extras of one flight booking (ADR 0061): what the supplier offers, what the customer chose and the server's price
 * for it. Provided by the booking page, so the choices last as long as the page; they are not ordered or charged yet.
 */
@Injectable()
export class AddOnsStore {
  private readonly api = inject(Api);
  private offerId = '';
  private timer: ReturnType<typeof setTimeout> | undefined;
  private asked = 0;

  readonly status = signal<'idle' | 'loading' | 'ready' | 'error'>('idle');
  readonly offered = signal<FlightAddOnsResponse | null>(null);
  readonly travellers = signal<readonly AddOnTraveller[]>([]);
  private readonly legs = signal<readonly FlightLegResponse[]>([]);
  private readonly choices = signal<Choices>(nothing);

  /** The server's price for the current choices; null while nothing is chosen. */
  readonly quote = signal<FlightAddOnQuoteResponse | null>(null);
  readonly pricing = signal(false);
  readonly quoteFailed = signal(false);

  /** An infant on a lap has no seat, meal or bag of its own. */
  readonly seated = computed(() => this.travellers().filter((t) => t.type !== 'Infant'));
  readonly nothingOffered = computed(() => {
    const offered = this.offered();
    return !!offered && !offered.flights.length && !offered.bags.length && !offered.insurance;
  });
  /** The flights, and the journeys for bags, as "LHR → JFK". */
  readonly flightNames = computed(() =>
    (this.offered()?.flights ?? []).map((f) => {
      const segment = this.legs()[f.slice]?.segments[f.segment];
      return segment ? `${segment.origin} → ${segment.destination}` : `Flight ${f.segment + 1}`;
    }),
  );
  readonly journeyNames = computed(() =>
    (this.offered()?.bags ?? []).map((b) => {
      const segments = this.legs()[b.slice]?.segments;
      return segments?.length
        ? `${segments[0].origin} → ${segments[segments.length - 1].destination}`
        : `Journey ${b.slice + 1}`;
    }),
  );
  readonly insurance = computed(() => this.choices().insurance);
  readonly seatCount = computed(() => Object.keys(this.choices().seats).length);
  readonly mealCount = computed(() =>
    Object.values(this.choices().meals)
      .flatMap((meals) => Object.values(meals))
      .reduce((sum, quantity) => sum + quantity, 0),
  );
  readonly bagCount = computed(() => Object.keys(this.choices().bags).length);

  constructor() {
    inject(DestroyRef).onDestroy(() => this.clear());
  }

  /** Opens the extras of this selection; the choices stay when the customer comes back to the step. */
  open(
    offerId: string,
    legs: readonly FlightLegResponse[],
    travellers: readonly AddOnTraveller[],
  ): void {
    if (offerId !== this.offerId) {
      this.clear();
      this.offerId = offerId;
    }
    this.legs.set(legs);
    this.travellers.set(travellers);
    if (this.status() !== 'ready' && this.status() !== 'loading') {
      void this.load();
    }
  }

  async load(): Promise<void> {
    const offerId = this.offerId;
    this.status.set('loading');
    try {
      const offered = await this.api.invoke(listFlightAddOns, { selectedOfferId: offerId });
      if (offerId === this.offerId) {
        this.offered.set(offered);
        this.status.set('ready');
      }
    } catch {
      if (offerId === this.offerId) {
        this.status.set('error');
      }
    }
  }

  clear(): void {
    clearTimeout(this.timer);
    this.asked++;
    this.offerId = '';
    this.status.set('idle');
    this.offered.set(null);
    this.travellers.set([]);
    this.choices.set(nothing);
    this.quote.set(null);
    this.pricing.set(false);
    this.quoteFailed.set(false);
  }

  seat(flight: number, traveller: number): ChosenSeat | null {
    return this.choices().seats[key(flight, traveller)] ?? null;
  }

  /** Who sits there on this flight: the traveller's index, or -1. */
  seatedAt(flight: number, row: number, column: string): number {
    return this.seated().findIndex((_, traveller) => {
      const seat = this.seat(flight, traveller);
      return seat?.row === row && seat.column === column;
    });
  }

  chooseSeat(flight: number, traveller: number, seat: ChosenSeat | null): void {
    this.change({ seats: changed(this.choices().seats, key(flight, traveller), seat) });
  }

  clearSeats(): void {
    this.change({ seats: {} });
  }

  meals(flight: number, traveller: number): Readonly<Record<string, number>> {
    return this.choices().meals[key(flight, traveller)] ?? {};
  }

  mealsChosen(flight: number, traveller: number): number {
    return Object.values(this.meals(flight, traveller)).reduce((sum, n) => sum + n, 0);
  }

  /** One more or one fewer of a meal, within what the airline serves one traveller. */
  addMeal(flight: number, traveller: number, code: string, by: 1 | -1): void {
    const meals = this.meals(flight, traveller);
    const quantity = (meals[code] ?? 0) + by;
    const most = this.offered()?.flights[flight]?.mealsPerTraveller ?? 0;
    if (quantity < 0 || this.mealsChosen(flight, traveller) + by > most) {
      return;
    }
    const next = changed(meals, code, quantity || null);
    this.change({
      meals: changed(
        this.choices().meals,
        key(flight, traveller),
        Object.keys(next).length ? next : null,
      ),
    });
  }

  bag(journey: number, traveller: number): string | null {
    return this.choices().bags[key(journey, traveller)] ?? null;
  }

  chooseBag(journey: number, traveller: number, code: string | null): void {
    this.change({ bags: changed(this.choices().bags, key(journey, traveller), code) });
  }

  chooseInsurance(wanted: boolean): void {
    this.change({ insurance: wanted });
  }

  /** Prices the choices again after a failure. */
  retryQuote(): void {
    this.priceSoon(0);
  }

  private change(change: Partial<Choices>): void {
    this.choices.update((choices) => ({ ...choices, ...change }));
    this.priceSoon(quoteAfter);
  }

  private priceSoon(wait: number): void {
    clearTimeout(this.timer);
    const ask = ++this.asked; // an answer to an earlier question is ignored
    this.quoteFailed.set(false);
    const body = this.request();
    if (!body) {
      this.quote.set(null);
      this.pricing.set(false);
      return;
    }
    this.pricing.set(true);
    this.timer = setTimeout(() => void this.price(ask, body), wait);
  }

  private async price(ask: number, body: FlightAddOnChoicesRequest): Promise<void> {
    try {
      const quote = await this.api.invoke(quoteFlightAddOns, {
        selectedOfferId: this.offerId,
        body,
      });
      if (ask === this.asked) {
        this.quote.set(quote);
        this.pricing.set(false);
      }
    } catch {
      if (ask === this.asked) {
        this.quote.set(null); // never a price for other choices than these
        this.pricing.set(false);
        this.quoteFailed.set(true);
      }
    }
  }

  private request(): FlightAddOnChoicesRequest | null {
    const { seats, meals, bags, insurance } = this.choices();
    const offered = this.offered();
    if (!offered || (!this.seatCount() && !this.mealCount() && !this.bagCount() && !insurance)) {
      return null;
    }
    const at = (place: string) => place.split('-').map(Number);
    const flight = (index: number) => ({
      slice: offered.flights[index].slice,
      segment: offered.flights[index].segment,
    });
    return {
      seats: Object.entries(seats).map(([place, seat]) => {
        const [f, traveller] = at(place);
        return { traveller, ...flight(f), ...seat };
      }),
      meals: Object.entries(meals).flatMap(([place, chosen]) => {
        const [f, traveller] = at(place);
        return Object.entries(chosen).map(([code, quantity]) => ({
          traveller,
          ...flight(f),
          code,
          quantity,
        }));
      }),
      bags: Object.entries(bags).map(([place, code]) => {
        const [journey, traveller] = at(place);
        return { traveller, slice: offered.bags[journey].slice, code };
      }),
      insurance: insurance === true,
    };
  }
}

/** The record with this entry set, or without it. */
function changed<T>(
  record: Readonly<Record<string, T>>,
  name: string,
  value: T | null,
): Record<string, T> {
  const next = { ...record };
  if (value === null) {
    delete next[name];
  } else {
    next[name] = value;
  }
  return next;
}
