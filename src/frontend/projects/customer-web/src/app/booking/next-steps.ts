/** What the customer does or can expect next, for one order status (CUS-15). */
export interface NextSteps {
  readonly steps: readonly string[];
}

/**
 * "What happens next" (CUS-15): copy only, chosen by the server's order status and the product (Flight or Hotel). It
 * promises nothing the server has not stated, and gives generic check-in advice (the airline's own rules apply; the
 * wording is CQ-4). Each line stays true however long the page is open and for every server state behind the status
 * (Pending also covers a flight waiting for tickets and an order in manual review), and it does not repeat the page's
 * own status message. Null where the page itself is the next step (waiting for details and payment) or for a status it
 * does not know.
 */
export function nextSteps(status: string, product: string): NextSteps | null {
  const hotel = product === 'Hotel';
  const supplier = hotel ? 'hotel' : 'airline';
  const confirmed = hotel
    ? [
        'Keep the booking reference from your confirmation email for your stay.',
        'At check-in, give the hotel your booking reference and show an identity document for the lead guest.',
        'To cancel your stay, ask us on this page. Our team handles it with the hotel, and the cancellation terms shown here apply.',
      ]
    : [
        'Keep the booking reference and e-ticket numbers from your confirmation email for your trip.',
        'Check in with the airline, usually online from 24 to 48 hours before departure. Each airline sets its own check-in times and baggage rules.',
        'Take a valid passport or identity document for each traveller, as the airline and your destination require, and arrive at the airport in good time.',
      ];
  switch (status) {
    case 'Confirmed':
      return { steps: confirmed };
    case 'PartiallyConfirmed':
      return {
        steps: [
          `Part of your booking is confirmed. You are charged only for what the ${supplier} confirmed. Anything else is released or refunded, as shown on this page.`,
          ...confirmed,
        ],
      };
    case 'Pending':
      return {
        steps: [
          'We email you the result as soon as your booking is final, and this page shows it too.',
          'You are charged only once your booking is complete.',
        ],
      };
    case 'Failed':
    case 'Abandoned':
      return {
        steps: [
          'Nothing was charged. Your bank may take a few days to show any held amount as released.',
          hotel
            ? 'You can search again for another stay.'
            : 'You can search again for another flight.',
        ],
      };
    case 'Cancelled':
      return {
        steps: [
          'Your booking is cancelled. If a refund is due, it is shown on this page and we email you when it is sent.',
        ],
      };
    default:
      return null;
  }
}

const icons = {
  ticket:
    'M3 9a2 2 0 0 1 0 6v2a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-2a2 2 0 0 1 0-6V7a2 2 0 0 0-2-2H5a2 2 0 0 0-2 2zM13 5v2M13 17v2M13 11v2',
  clock: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 7v5l3 2',
  document: 'M6 2h9l5 5v13a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2zM14 2v6h6M8 13h8M8 17h5',
  info: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 16v-5M12 8h.01',
} as const;

/** Decorative: a step's icon, as the drawing of its path. Booked trips end with the same three steps. */
export function stepIcon(status: string, index: number, count: number): string {
  if (status !== 'Confirmed' && status !== 'PartiallyConfirmed') {
    return icons.info;
  }
  return [icons.ticket, icons.clock, icons.document][index - (count - 3)] ?? icons.info;
}
