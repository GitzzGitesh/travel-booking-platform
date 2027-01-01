import { TestBed } from '@angular/core/testing';
import type { FarePenaltyResponse } from '@travel-booking/api-client';
import {
  type FareTerms,
  bagText,
  fareLines,
  penaltyPeriods,
  recommendedOption,
} from './fare-terms';
import { PenaltyTimeline } from './penalty-timeline';

const penalty = (
  kind: FarePenaltyResponse['kind'],
  allowance: FarePenaltyResponse['allowance'],
  hours: number | null,
  amount?: string,
): FarePenaltyResponse => ({
  kind,
  allowance,
  fee: amount ? { amount, currency: 'TND' } : null,
  untilHoursBeforeDeparture: hours,
  untilLocal: hours === null ? null : `2027-02-0${hours ? 9 : 10}T12:40:00`,
});

const flexi: FareTerms = {
  family: 'Flexi',
  refund: 'AllowedWithFee',
  change: 'Free',
  seatSelection: 'Included',
  meal: 'ForAFee',
  baggage: { cabinBags: 1, cabinBagMaxWeightKg: 8, checkedBags: 2, checkedBagMaxWeightKg: 23 },
  penalties: [
    penalty('Cancellation', 'Free', 72),
    penalty('Cancellation', 'AllowedWithFee', 24, '40.000'),
    penalty('Cancellation', 'AllowedWithFee', 3, '90.000'),
    penalty('Cancellation', 'NotAllowed', 0),
    penalty('Cancellation', 'NotAllowed', null),
  ],
};

const plain = (text: string | null | undefined) => (text ?? '').replace(/\s+/g, ' ').trim();

describe('fare terms', () => {
  it('reads the periods up to departure, from free to not possible', () => {
    const periods = penaltyPeriods(flexi, 'Cancellation');
    expect(periods.map((p) => p.level)).toEqual(['free', 'fee', 'high', 'none']);
    expect(periods.map((p) => plain(p.charge))).toEqual([
      'Free',
      'TND 40.000',
      'TND 90.000',
      'Not allowed',
    ]);
    expect(periods.at(-1)!.untilLocal).toBeNull(); // it ends with the departure
  });

  it('tells no half story: one period the airline does not state hides them all', () => {
    const unsure = {
      ...flexi,
      penalties: [...flexi.penalties!, penalty('Change', 'NotStated', 0)],
    };
    expect(penaltyPeriods(unsure, 'Change')).toEqual([]);
  });

  it('never guesses what is not stated', () => {
    const lines = fareLines({ refund: 'NotStated', change: 'NotStated', baggage: null });
    expect(new Set(lines.map((l) => l.text))).toEqual(new Set(['Ask the airline']));
    expect(bagText(undefined, 23)).toBeNull();
  });

  it('puts every fare in the same lines', () => {
    expect(fareLines(flexi).map((l) => plain(`${l.label}: ${l.text}`))).toEqual([
      'Cabin bag: 1 bag, 8 kg',
      'Checked bag: 2 bags, 23 kg each',
      'Seat choice: Included',
      'Meal: For a fee',
      'Cancellation fee: Free',
      'Date change fee: Free',
      'Refundable: Yes',
    ]);
  });

  it('recommends the middle of three, and nothing of two', () => {
    const option = (offerId: string) => ({ offerId }) as never;
    expect(recommendedOption([option('a'), option('b'), option('c')])).toBe('b');
    expect(recommendedOption([option('a'), option('b')])).toBeNull();
  });

  it('draws the timeline with each charge in words and the moment it ends', async () => {
    const fixture = TestBed.createComponent(PenaltyTimeline);
    fixture.componentRef.setInput('fare', flexi);
    fixture.componentRef.setInput('kind', 'Cancellation');
    fixture.componentRef.setInput('departureLocal', '2027-02-10T12:40:00');
    await fixture.whenStable();
    const rows = [...(fixture.nativeElement as HTMLElement).querySelectorAll('li')];
    expect(rows.map((r) => r.className)).toEqual(['free', 'fee', 'high', 'none']);
    expect(plain(rows[1].textContent)).toContain('TND 40.000');
    expect(plain(rows[1].textContent)).toContain('24 h before');
    expect(plain(rows[3].textContent)).toContain('Departure');

    fixture.componentRef.setInput('kind', 'Change'); // nothing stated: no empty timeline
    await fixture.whenStable();
    expect((fixture.nativeElement as HTMLElement).querySelector('ol')).toBeNull();
  });
});
