import type { FlightOfferResponse, FlightSliceResponse } from '@travel-booking/api-client';
import { airlineName, formatDuration, formatMoney } from './flight-format';

/**
 * Client-side filters and sorting over the offers ALREADY returned by one search. Every facet is derived from
 * the response (segments, local times, carrier codes, price); nothing is invented, and nothing is priced here.
 */
export type SortOrder = 'price' | 'departure' | 'arrival';
export type Stops = 0 | 1 | 2;
export type TimeOfDay = 'early' | 'morning' | 'afternoon' | 'evening';
/** What a fare states it includes: a checked bag, or a refund (free or with a fee). Never assumed when not stated. */
export type FareFeature = 'checkedBag' | 'refundable';

export interface OfferFilters {
  readonly stops: readonly Stops[];
  readonly times: readonly TimeOfDay[];
  readonly carriers: readonly string[];
  readonly fare: readonly FareFeature[];
  /** The highest total to show, one of the price facet's steps (an API amount string); null for any price. */
  readonly maxPrice: string | null;
  /** The longest journey to show, in minutes, one of the journey facet's steps; null for any length. */
  readonly maxJourneyMinutes: number | null;
}

export interface Facet<T> {
  readonly value: T;
  readonly label: string;
  readonly count: number;
}

export interface Facets {
  readonly stops: readonly Facet<Stops>[];
  readonly times: readonly Facet<TimeOfDay>[];
  readonly carriers: readonly Facet<string>[];
  readonly fare: readonly Facet<FareFeature>[];
  /**
   * The offers' distinct totals, lowest first: only when every offer is in one currency and there are two or more
   * totals to choose between. Amounts stay strings, compared exactly (compareDecimal), never as floats.
   */
  readonly price: { readonly currency: string; readonly steps: readonly string[] } | null;
  /** The offers' distinct journey times (an offer's longest leg), shortest first: only when every leg's time is known. */
  readonly journey: { readonly steps: readonly number[] } | null;
}

export const noFilters: OfferFilters = {
  stops: [],
  times: [],
  carriers: [],
  fare: [],
  maxPrice: null,
  maxJourneyMinutes: null,
};

const fareLabels: Record<FareFeature, string> = {
  checkedBag: 'Checked bag included',
  refundable: 'Refundable (fees may apply)',
};

export const sortOrders: readonly { value: SortOrder; label: string }[] = [
  { value: 'price', label: 'Cheapest' },
  { value: 'departure', label: 'Earliest departure' },
  { value: 'arrival', label: 'Earliest arrival' },
];

const stopLabels: Record<Stops, string> = { 0: 'Nonstop', 1: '1 stop', 2: '2+ stops' };

const timeLabels: Record<TimeOfDay, string> = {
  early: 'Early morning (00:00–05:59)',
  morning: 'Morning (06:00–11:59)',
  afternoon: 'Afternoon (12:00–17:59)',
  evening: 'Evening (18:00–23:59)',
};

export function stopsIn(slice: FlightSliceResponse): number {
  return slice.segments.length - 1;
}

/** The most stops on any leg: "Nonstop" means every leg is nonstop. */
function stopsOf(offer: FlightOfferResponse): Stops {
  return Math.min(2, Math.max(...offer.slices.map(stopsIn))) as Stops;
}

/** When the outbound flight leaves, by the local clock at the departure airport. */
function timeOf(offer: FlightOfferResponse): TimeOfDay {
  const hour = Number(offer.slices[0].segments[0].departureLocal.slice(11, 13));
  return hour < 6 ? 'early' : hour < 12 ? 'morning' : hour < 18 ? 'afternoon' : 'evening';
}

export function carriersOf(offer: FlightOfferResponse): string[] {
  return [
    ...new Set(offer.slices.flatMap((s) => s.segments.map((segment) => segment.marketingCarrier))),
  ];
}

/** The fare features an offer STATES: NotStated, or no baggage information, never matches. */
function fareOf(offer: FlightOfferResponse): FareFeature[] {
  const features: FareFeature[] = [];
  if ((offer.fare.baggage?.checkedBags ?? 0) >= 1) features.push('checkedBag');
  if (offer.fare.refund === 'Free' || offer.fare.refund === 'AllowedWithFee') {
    features.push('refundable');
  }
  return features;
}

/** The offer's longest leg, in minutes; null when any leg's journey time is unknown. */
function journeyOf(offer: FlightOfferResponse): number | null {
  const minutes = offer.slices.map((slice) => slice.durationMinutes);
  return minutes.some((m) => m == null) ? null : Math.max(...(minutes as number[]));
}

function priceFacet(offers: readonly FlightOfferResponse[]): Facets['price'] {
  const currencies = new Set(offers.map((o) => o.totalPrice.currency));
  if (currencies.size !== 1) return null;
  const steps: string[] = [];
  for (const amount of offers.map((o) => o.totalPrice.amount).sort(compareDecimal)) {
    if (!steps.length || compareDecimal(steps[steps.length - 1], amount) !== 0) steps.push(amount);
  }
  return steps.length >= 2 ? { currency: [...currencies][0], steps } : null;
}

function journeyFacet(offers: readonly FlightOfferResponse[]): Facets['journey'] {
  const minutes = offers.map(journeyOf);
  if (!offers.length || minutes.some((m) => m === null)) return null;
  const steps = [...new Set(minutes as number[])].sort((a, b) => a - b);
  return steps.length >= 2 ? { steps } : null;
}

function facet<T extends string | number>(
  values: T[],
  label: (value: T) => string,
  order: (a: T, b: T) => number,
): Facet<T>[] {
  const counts = new Map<T, number>();
  values.forEach((v) => counts.set(v, (counts.get(v) ?? 0) + 1));
  return [...counts.entries()]
    .sort(([a], [b]) => order(a, b))
    .map(([value, count]) => ({ value, label: label(value), count }));
}

const timeOrder: TimeOfDay[] = ['early', 'morning', 'afternoon', 'evening'];

/** "Tunisair (TU)", or the code alone when our airline list does not know it. */
export function carrierLabel(code: string, names: ReadonlyMap<string, string>): string {
  const name = airlineName(code, names);
  return name === code ? code : `${name} (${code})`;
}

const fareOrder: FareFeature[] = ['checkedBag', 'refundable'];

export function facetsOf(
  offers: readonly FlightOfferResponse[],
  airlineNames: ReadonlyMap<string, string> = new Map(),
): Facets {
  return {
    stops: facet(
      offers.map(stopsOf),
      (s) => stopLabels[s],
      (a, b) => a - b,
    ),
    times: facet(
      offers.map(timeOf),
      (t) => timeLabels[t],
      (a, b) => timeOrder.indexOf(a) - timeOrder.indexOf(b),
    ),
    carriers: facet(
      offers.flatMap(carriersOf),
      (c) => carrierLabel(c, airlineNames),
      (a, b) => a.localeCompare(b),
    ),
    fare: facet(
      offers.flatMap(fareOf),
      (f) => fareLabels[f],
      (a, b) => fareOrder.indexOf(a) - fareOrder.indexOf(b),
    ),
    price: priceFacet(offers),
    journey: journeyFacet(offers),
  };
}

export function applyFilters(
  offers: readonly FlightOfferResponse[],
  filters: OfferFilters,
): FlightOfferResponse[] {
  return offers.filter(
    (offer) =>
      (!filters.stops.length || filters.stops.includes(stopsOf(offer))) &&
      (!filters.times.length || filters.times.includes(timeOf(offer))) &&
      (!filters.carriers.length || carriersOf(offer).some((c) => filters.carriers.includes(c))) &&
      filters.fare.every((feature) => fareOf(offer).includes(feature)) &&
      (filters.maxPrice === null ||
        compareDecimal(offer.totalPrice.amount, filters.maxPrice) <= 0) &&
      (filters.maxJourneyMinutes === null ||
        (journeyOf(offer) ?? Infinity) <= filters.maxJourneyMinutes),
  );
}

export function activeFilterCount(filters: OfferFilters): number {
  return (
    filters.stops.length +
    filters.times.length +
    filters.carriers.length +
    filters.fare.length +
    (filters.maxPrice === null ? 0 : 1) +
    (filters.maxJourneyMinutes === null ? 0 : 1)
  );
}

export type FilterGroup = keyof OfferFilters;

export interface FilterChip {
  readonly group: FilterGroup;
  readonly value: string | number;
  readonly label: string;
}

/**
 * The active filters as removable chips: "Nonstop", "Morning", "Airline Tunisair", "Checked bag included",
 * "Up to TND 540.000", "Up to 7h 30m".
 */
export function filterChips(
  filters: OfferFilters,
  facets: Facets,
  airlineNames: ReadonlyMap<string, string> = new Map(),
): FilterChip[] {
  const chips: FilterChip[] = [
    ...filters.stops.map((value) => ({ group: 'stops' as const, value, label: stopLabels[value] })),
    ...filters.times.map((value) => ({
      group: 'times' as const,
      value,
      label: timeLabels[value].replace(/ \(.*\)$/, ''),
    })),
    ...filters.carriers.map((value) => ({
      group: 'carriers' as const,
      value,
      label: `Airline ${airlineName(value, airlineNames)}`,
    })),
    ...filters.fare.map((value) => ({ group: 'fare' as const, value, label: fareLabels[value] })),
  ];
  if (filters.maxPrice !== null && facets.price) {
    chips.push({
      group: 'maxPrice',
      value: filters.maxPrice,
      label: `Up to ${formatMoney({ amount: filters.maxPrice, currency: facets.price.currency })}`,
    });
  }
  if (filters.maxJourneyMinutes !== null) {
    chips.push({
      group: 'maxJourneyMinutes',
      value: filters.maxJourneyMinutes,
      label: `Up to ${formatDuration(filters.maxJourneyMinutes)}`,
    });
  }
  return chips;
}

/** The filters without one chip's value. */
export function withoutFilter(
  filters: OfferFilters,
  group: FilterGroup,
  value: string | number,
): OfferFilters {
  if (group === 'maxPrice' || group === 'maxJourneyMinutes') {
    return { ...filters, [group]: null };
  }
  return {
    ...filters,
    [group]: (filters[group] as readonly (string | number)[]).filter((v) => v !== value),
  };
}

/** A stable sort; ties keep the API's order. */
export function sortOffers(
  offers: readonly FlightOfferResponse[],
  order: SortOrder,
): FlightOfferResponse[] {
  const outbound = (o: FlightOfferResponse) => o.slices[0].segments;
  const compare: Record<SortOrder, (a: FlightOfferResponse, b: FlightOfferResponse) => number> = {
    price: (a, b) =>
      a.totalPrice.currency.localeCompare(b.totalPrice.currency) ||
      compareDecimal(a.totalPrice.amount, b.totalPrice.amount),
    // Local times at the same origin (or destination) airport compare directly as ISO strings.
    departure: (a, b) => outbound(a)[0].departureLocal.localeCompare(outbound(b)[0].departureLocal),
    arrival: (a, b) =>
      outbound(a).at(-1)!.arrivalLocal.localeCompare(outbound(b).at(-1)!.arrivalLocal),
  };
  return [...offers].sort(compare[order]);
}

/** Compares non-negative decimal strings exactly ("245.5" < "1000"), with no floating-point conversion. */
export function compareDecimal(a: string, b: string): number {
  const [ai, af = ''] = a.split('.');
  const [bi, bf = ''] = b.split('.');
  const intA = ai.replace(/^0+(?=\d)/, '');
  const intB = bi.replace(/^0+(?=\d)/, '');
  if (intA.length !== intB.length) return intA.length - intB.length;
  if (intA !== intB) return intA < intB ? -1 : 1;
  const width = Math.max(af.length, bf.length);
  const fa = af.padEnd(width, '0');
  const fb = bf.padEnd(width, '0');
  return fa === fb ? 0 : fa < fb ? -1 : 1;
}
