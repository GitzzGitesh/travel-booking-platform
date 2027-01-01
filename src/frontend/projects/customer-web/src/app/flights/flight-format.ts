import type { FareAllowance, FlightFareResponse, MoneyResponse } from '@travel-booking/api-client';
import { displayLocale } from '../display-locale';

/**
 * Formats money from the API's STRING amount (api-design rules), without converting it to a float first:
 * Intl.NumberFormat formats decimal strings exactly (ES2023). The scale is the adapter's until pricing rounds to
 * ISO minor units (ADR 0010), so no fixed number of decimals is assumed.
 */
export function formatMoney(money: MoneyResponse, locale = displayLocale): string {
  const format = new Intl.NumberFormat(locale, {
    style: 'currency',
    currency: money.currency,
    maximumFractionDigits: 20,
  });
  // TypeScript's ES2022 lib types format() as number-only; the runtime accepts a numeric string.
  return format.format(money.amount as unknown as number);
}

/** "2027-02-14T07:05:00" (a LOCAL airport time, ADR 0010) → "07:05". Never converted between time zones. */
export function localTime(localDateTime: string): string {
  return localDateTime.slice(11, 16);
}

/** "2027-02-14T07:05:00" → "Sun, 14 Feb", formatted as the calendar date at that airport. */
export function localDate(localDateTime: string, locale = displayLocale): string {
  const [year, month, day] = localDateTime.slice(0, 10).split('-').map(Number);
  return new Intl.DateTimeFormat(locale, {
    weekday: 'short',
    day: 'numeric',
    month: 'short',
    timeZone: 'UTC',
  }).format(new Date(Date.UTC(year, month - 1, day)));
}

/** "1990-05-17" (a date with no time, e.g. a date of birth) → "17 May 1990": the same calendar date everywhere. */
export function calendarDate(date: string, locale = displayLocale): string {
  const [year, month, day] = date.slice(0, 10).split('-').map(Number);
  return new Intl.DateTimeFormat(locale, {
    day: 'numeric',
    month: 'long',
    year: 'numeric',
    timeZone: 'UTC',
  }).format(new Date(Date.UTC(year, month - 1, day)));
}

/**
 * An instant from the API ("2026-10-04T08:00:00+00:00", e.g. when an order was made) → "4 October 2026": the
 * calendar date in the customer's own time zone, unlike `localDate`, which keeps an airport's.
 */
export function instantDate(instant: string, locale = displayLocale): string {
  return new Intl.DateTimeFormat(locale, { day: 'numeric', month: 'long', year: 'numeric' }).format(
    new Date(instant),
  );
}

/** Flying time from the API's minutes: 475 → "7h 55m", 60 → "1h", 45 → "45m". */
export function formatDuration(minutes: number): string {
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  if (hours === 0) return `${rest}m`;
  return rest === 0 ? `${hours}h` : `${hours}h ${rest}m`;
}

const allowances: Record<FareAllowance, { refund: string; change: string } | null> = {
  NotStated: null,
  NotAllowed: { refund: 'Non-refundable', change: 'No changes' },
  AllowedWithFee: { refund: 'Refundable with a fee', change: 'Changes with a fee' },
  Free: { refund: 'Free refund', change: 'Free changes' },
};

/** One thing the fare includes; the kind chooses its icon. */
export interface FareFact {
  readonly kind: 'baggage' | 'refund' | 'change';
  readonly text: string;
}

/**
 * What the fare includes, from what the supplier states: e.g. "1 checked bag (23 kg)", "Refundable with a fee",
 * "Free changes". Anything the supplier does not state is left out, never guessed.
 */
export function fareFacts(fare: FlightFareResponse): FareFact[] {
  const facts: FareFact[] = [];
  if (fare.baggage) {
    const bags = fare.baggage.checkedBags;
    const weight = fare.baggage.checkedBagMaxWeightKg;
    facts.push({
      kind: 'baggage',
      text:
        bags === 0
          ? 'No checked bag'
          : `${bags} checked ${bags === 1 ? 'bag' : 'bags'}${weight ? ` (${weight} kg)` : ''}`,
    });
  }
  const refund = allowances[fare.refund];
  const change = allowances[fare.change];
  if (refund) facts.push({ kind: 'refund', text: refund.refund });
  if (change) facts.push({ kind: 'change', text: change.change });
  return facts;
}

/** The same facts as plain text. */
export function fareSummary(fare: FlightFareResponse): string[] {
  return fareFacts(fare).map((fact) => fact.text);
}

/** An airline's name from the search's airline list (our reference data), or its code when the list does not know it. */
export function airlineName(code: string, names: ReadonlyMap<string, string>): string {
  return names.get(code) ?? code;
}

/**
 * A booked flight as the customer reads it (CUS-04): "Tunisair TU712", the airline's name from our reference data
 * before the flight number, or the flight number alone for an airline outside it (never a blank, F-135).
 */
export function bookedFlight(segment: {
  flightNumber: string;
  marketingCarrierName?: string | null;
}): string {
  const name = segment.marketingCarrierName?.trim();
  return name ? `${name} ${segment.flightNumber}` : segment.flightNumber;
}
