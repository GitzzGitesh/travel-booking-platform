import type { CancellationTermsResponse } from '@travel-booking/api-client';
import { displayLocale } from '../display-locale';
import { formatMoney } from '../flights/flight-format';

/**
 * A hotel stay's agreed cancellation terms, which its refund follows (ADR 0030 §7), as one sentence: the deadline in
 * the hotel's own time zone, labelled, as in the search results (ADR 0010); in the customer's zone, labelled, only when
 * the hotel's is not known. Null when the item has no such terms (a flight).
 */
export function cancellationTermsText(
  terms: CancellationTermsResponse | null | undefined,
  timeZone?: string,
  now = new Date(),
): string | null {
  if (!terms) {
    return null;
  }
  if (!terms.refundable || !terms.freeCancellationUntil) {
    return 'This rate is non-refundable: nothing is refunded if you cancel.';
  }
  const deadline = new Intl.DateTimeFormat(displayLocale, {
    day: 'numeric',
    month: 'short',
    year: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
    timeZone,
    timeZoneName: 'short',
  }).format(new Date(terms.freeCancellationUntil));
  if (new Date(terms.freeCancellationUntil) <= now) {
    return terms.penaltyAfterDeadline
      ? `Free cancellation ended on ${deadline}: ${formatMoney(terms.penaltyAfterDeadline)} is kept if you cancel.`
      : `Free cancellation ended on ${deadline}: nothing is refunded if you cancel.`;
  }
  const after = terms.penaltyAfterDeadline
    ? `after that, ${formatMoney(terms.penaltyAfterDeadline)} is kept`
    : 'after that, nothing is refunded';
  return `Free cancellation if you ask before ${deadline}; ${after}.`;
}
