import { TestBed } from '@angular/core/testing';
import type { FarePenaltyKind, FarePenaltyResponse } from '@travel-booking/api-client';
import type { FareTerms } from './fare-terms';
import { PenaltyTimeline } from './penalty-timeline';

const penalty = (
  allowance: FarePenaltyResponse['allowance'],
  untilHoursBeforeDeparture: number | null,
  untilLocal: string | null,
  amount?: string,
  kind: FarePenaltyKind = 'Cancellation',
) =>
  ({
    kind,
    allowance,
    untilHoursBeforeDeparture,
    untilLocal,
    fee: amount ? { amount, currency: 'TND' } : null,
  }) as FarePenaltyResponse;

const fare = (...penalties: FarePenaltyResponse[]): FareTerms => ({
  refund: 'AllowedWithFee',
  change: 'AllowedWithFee',
  baggage: null,
  penalties,
});

async function render(terms: FareTerms, kind: FarePenaltyKind = 'Cancellation') {
  const fixture = TestBed.createComponent(PenaltyTimeline);
  fixture.componentRef.setInput('fare', terms);
  fixture.componentRef.setInput('kind', kind);
  fixture.componentRef.setInput('departureLocal', '2027-02-14T07:05:00');
  await fixture.whenStable();
  const element = fixture.nativeElement as HTMLElement;
  const text = (node: Element | null) => node?.textContent?.replace(/\s+/g, ' ').trim();
  return {
    heading: text(element.querySelector('h3')),
    periods: [...element.querySelectorAll('li')].map((li) => ({
      level: li.className,
      charge: text(li.querySelector('.charge')),
      until: text(li.querySelector('.until')),
    })),
  };
}

describe('PenaltyTimeline', () => {
  it('shows each period with its charge in words, and ends the last one at departure', async () => {
    const shown = await render(
      fare(
        penalty('Free', 72, '2027-02-11T07:05:00'),
        penalty('AllowedWithFee', 24, '2027-02-13T07:05:00', '70.800'),
        penalty('AllowedWithFee', 4, '2027-02-14T03:05:00', '120.000'),
        penalty('NotAllowed', 0, '2027-02-14T07:05:00'),
      ),
    );

    expect(shown.heading).toBe('If you cancel');
    expect(shown.periods.map((p) => p.level)).toEqual(['free', 'fee', 'high', 'none']);
    expect(shown.periods[0].charge).toBe('Free');
    expect(shown.periods[1].charge).toContain('70.800');
    expect(shown.periods[2].charge).toContain('120.000');
    expect(shown.periods[3].charge).toBe('Not allowed');
    expect(shown.periods[0].until).toMatch(/^until .*11 Feb.*07:05 72 h before$/);
    expect(shown.periods[3].until).toMatch(/^until .*14 Feb.*07:05 Departure$/);
  });

  it('leaves out what applies only after departure, and the other kind of penalty', async () => {
    const shown = await render(
      fare(
        penalty('NotAllowed', null, null, undefined, 'Cancellation'),
        penalty('Free', 0, '2027-02-14T07:05:00', undefined, 'Change'),
        penalty('NotAllowed', null, null, undefined, 'Change'),
      ),
      'Change',
    );

    expect(shown.heading).toBe('If you change your date');
    expect(shown.periods.map((p) => p.charge)).toEqual(['Free']);
  });

  it('says that a fee applies when the airline states no amount', async () => {
    const shown = await render(fare(penalty('AllowedWithFee', null, null)));

    expect(shown.periods.map((p) => p.charge)).toEqual(['A fee applies']);
  });

  it('shows nothing when the airline states no periods, or not all of them', async () => {
    const nothing = { heading: undefined, periods: [] };

    expect(await render(fare())).toEqual(nothing);
    expect(
      await render(fare(penalty('Free', 24, '2027-02-13T07:05:00'), penalty('NotStated', 0, null))),
    ).toEqual(nothing);
  });
});
