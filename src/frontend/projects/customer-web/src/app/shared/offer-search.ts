import { HttpErrorResponse } from '@angular/common/http';
import type {
  HttpValidationProblemDetails,
  MoneyResponse,
  ProblemDetails,
  SelectedOfferProblemResponse,
} from '@travel-booking/api-client';
import { displayLocale } from '../display-locale';
import { isProblem, problemBody } from './problems';

// What the flight and the hotel search have in common: search, choose, check the price, start the booking.

/** Why a search gave no results, in words for the customer. */
export interface SearchFailure {
  readonly kind: 'error';
  readonly title: string;
  readonly message: string;
  readonly details: readonly string[];
  /** A temporary problem: the same search may work if tried again. */
  readonly retryable: boolean;
}

/**
 * Branches on HTTP status, which the OpenAPI contract documents (400, 422, 503), and reads the body with the generated
 * problem types: never hand-written API shapes (frontend rules).
 */
export function searchFailure(error: unknown, product: 'Flight' | 'Hotel'): SearchFailure {
  switch (error instanceof HttpErrorResponse ? error.status : 0) {
    case 400:
      return {
        kind: 'error',
        title: 'Please check your search',
        message: 'Some search details could not be used.',
        details: Object.values(
          problemBody<HttpValidationProblemDetails>(error)?.errors ?? {},
        ).flat(),
        retryable: false,
      };
    case 422:
      return {
        kind: 'error',
        title: 'We couldn’t run this search',
        message: 'This search could not be processed. Please change your search and try again.',
        details: [],
        retryable: false,
      };
    case 503:
      return {
        kind: 'error',
        title: `${product} search is busy right now`,
        message: `${product} search is temporarily unavailable. Please try again in a moment.`,
        details: [],
        retryable: true,
      };
    default:
      return {
        kind: 'error',
        title: 'Something went wrong',
        message: 'Something went wrong. Please try again.',
        details: [],
        retryable: true,
      };
  }
}

/** A new price the supplier answered with, to accept by its quote id; never applied without the customer's decision. */
export interface PriceChange {
  readonly previous: MoneyResponse;
  readonly next: MoneyResponse;
  /** Our service fee before and after (ADR 0038): a fee change alone is a price change too (F-05). */
  readonly previousFee: MoneyResponse | null;
  readonly nextFee: MoneyResponse | null;
  readonly quoteId: string;
}

/** F-01: the new price in a refused price check, or null when it was refused for another reason. */
export function priceChange(error: unknown): PriceChange | null {
  const problem = problemBody<SelectedOfferProblemResponse>(error);
  return isProblem(error, 422, 'price-changed') &&
    problem?.previousTotalPrice &&
    problem.newTotalPrice &&
    problem.priceQuoteId
    ? {
        previous: problem.previousTotalPrice,
        next: problem.newTotalPrice,
        previousFee: problem.previousServiceFee ?? null,
        nextFee: problem.newServiceFee ?? null,
        quoteId: problem.priceQuoteId,
      }
    : null;
}

/** F-02, F-03: the offer can no longer be booked; the customer searches again. Null for any other problem. */
export function offerGone(error: unknown): { readonly kind: 'soldOut' | 'expired' } | null {
  return isProblem(error, 422, 'sold-out')
    ? { kind: 'soldOut' }
    : isProblem(error, 422, 'offer-expired')
      ? { kind: 'expired' }
      : null;
}

/**
 * F-163: the sign-in had ended, so the server refused the selection and removed the old session. Selecting again works,
 * signed in or not. Null for any other problem.
 */
export function endedSession(
  error: unknown,
): { readonly kind: 'error'; readonly ended: true } | null {
  return error instanceof HttpErrorResponse && error.status === 401
    ? { kind: 'error', ended: true }
    : null;
}

/** The order this selection already became (a repeat after a lost answer), or null. */
export function existingOrder(error: unknown): string | null {
  const problem = problemBody<{ type?: unknown; orderId?: unknown }>(error);
  return problem?.type === 'selection-already-ordered' && typeof problem.orderId === 'string'
    ? problem.orderId
    : null;
}

/** Why the booking did not start, in words for the customer. */
export function bookingRefusal(error: unknown, chosen: 'flight' | 'room'): string {
  return error instanceof HttpErrorResponse && error.status === 401
    ? `Your session has ended. Sign in again, then select your ${chosen}.`
    : (problemBody<ProblemDetails>(error)?.title ??
        'We could not start your booking. Please try again.');
}

/** An instant in the customer's own time zone, labelled with that zone: until when an offer is held. */
export function customerMoment(instant: string): string {
  return new Intl.DateTimeFormat(displayLocale, {
    day: 'numeric',
    month: 'short',
    hour: '2-digit',
    minute: '2-digit',
    timeZoneName: 'short',
  }).format(new Date(instant));
}

/** Today's date in the user's own time zone, as yyyy-mm-dd for date inputs. */
export function localToday(): string {
  const now = new Date();
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
}
