import { cancellationTermsText } from './cancellation-terms';

describe('cancellationTermsText', () => {
  const terms = {
    refundable: true,
    freeCancellationUntil: '2026-11-08T12:00:00+00:00',
    penaltyAfterDeadline: { amount: '120.000', currency: 'TND' },
  };
  const text = (now: string, penalty = true) =>
    cancellationTermsText(
      penalty ? terms : { ...terms, penaltyAfterDeadline: null },
      'Asia/Tokyo',
      new Date(now),
    )!.replace(/\s/g, ' ');

  it("states the deadline in the hotel's own time zone, not the customer's", () => {
    expect(text('2026-11-01T00:00:00Z')).toMatch(
      /^Free cancellation if you ask before 8 Nov 2026, 21:00 \S+; after that, TND 120.000 is kept\.$/,
    );
  });

  it('says once the deadline has passed what cancelling costs now', () => {
    expect(text('2026-11-08T12:00:00Z')).toMatch(
      /^Free cancellation ended on 8 Nov 2026, 21:00 \S+: TND 120.000 is kept if you cancel\.$/,
    );
    expect(text('2026-11-09T00:00:00Z', false)).toContain('nothing is refunded if you cancel');
  });
});
