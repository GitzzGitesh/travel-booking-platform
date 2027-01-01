import type { FlightOfferResponse } from '@travel-booking/api-client';
import {
  activeFilterCount,
  applyFilters,
  bestValueOffers,
  compareDecimal,
  facetsOf,
  filterChips,
  noFilters,
  sortOffers,
  withoutFilter,
} from './flight-filtering';

function offer(
  id: string,
  amount: string,
  departs: string,
  legs: { carrier: string; via?: string }[] = [{ carrier: 'ZZ' }],
): FlightOfferResponse {
  const segments = legs.map((leg, i) => ({
    marketingCarrier: leg.carrier,
    flightNumber: `${leg.carrier}${i}`,
    origin: i === 0 ? 'LHR' : legs[i - 1].via!,
    destination: leg.via ?? 'JFK',
    departureLocal: `2027-02-14T${departs}:00`,
    arrivalLocal: `2027-02-14T${departs}:00`,
    operatingCarrier: null,
    durationMinutes: null,
    originTimeZone: null,
    destinationTimeZone: null,
  }));
  return {
    offerId: id,
    totalPrice: { amount, currency: 'XTS' },
    expiresAt: '2027-01-15T09:30:00+00:00',
    serviceFee: { amount: '0', currency: 'XTS' },
    fare: {
      priceBreakdown: null,
      validatingCarrier: null,
      baggage: null,
      refund: 'NotStated',
      change: 'NotStated',
      ticketingDeadline: null,
    },
    slices: [{ segments, durationMinutes: null }],
  };
}

const nonstopMorning = offer('a', '300', '07:05');
const oneStopEvening = offer('b', '99.99', '19:30', [
  { carrier: 'YY', via: 'BOS' },
  { carrier: 'ZZ' },
]);
const nonstopEarly = offer('c', '1000', '05:10');

describe('flight filtering', () => {
  it('derives facets with counts from the returned offers only', () => {
    const facets = facetsOf([nonstopMorning, oneStopEvening, nonstopEarly]);

    expect(facets.stops).toEqual([
      { value: 0, label: 'Nonstop', count: 2 },
      { value: 1, label: '1 stop', count: 1 },
    ]);
    expect(facets.times.map((t) => [t.value, t.count])).toEqual([
      ['early', 1],
      ['morning', 1],
      ['evening', 1],
    ]);
    expect(facets.carriers.map((c) => [c.value, c.count])).toEqual([
      ['YY', 1],
      ['ZZ', 3],
    ]);
  });

  it('combines groups with AND and options within a group with OR', () => {
    const offers = [nonstopMorning, oneStopEvening, nonstopEarly];

    expect(applyFilters(offers, noFilters)).toHaveLength(3);
    expect(applyFilters(offers, { ...noFilters, stops: [0] }).map((o) => o.offerId)).toEqual([
      'a',
      'c',
    ]);
    expect(
      applyFilters(offers, { ...noFilters, times: ['early', 'evening'] }).map((o) => o.offerId),
    ).toEqual(['b', 'c']);
    expect(applyFilters(offers, { ...noFilters, stops: [0], times: ['evening'] })).toHaveLength(0);
    expect(applyFilters(offers, { ...noFilters, carriers: ['YY'] }).map((o) => o.offerId)).toEqual([
      'b',
    ]);
  });

  it('sorts by exact price, then by local departure, keeping ties stable', () => {
    const offers = [nonstopMorning, oneStopEvening, nonstopEarly];

    expect(sortOffers(offers, 'price').map((o) => o.offerId)).toEqual(['b', 'a', 'c']);
    expect(sortOffers(offers, 'departure').map((o) => o.offerId)).toEqual(['c', 'a', 'b']);
    expect(offers.map((o) => o.offerId)).toEqual(['a', 'b', 'c']);
  });

  it('compares decimal strings without floating point', () => {
    expect(compareDecimal('245.5', '1000')).toBeLessThan(0);
    expect(compareDecimal('270', '270.00')).toBe(0);
    expect(compareDecimal('0.10', '0.09')).toBeGreaterThan(0);
    expect(compareDecimal('12345678901234567890.01', '12345678901234567890.1')).toBeLessThan(0);
  });

  describe('price, journey time, fare and airline names', () => {
    const withFare = (
      base: FlightOfferResponse,
      fare: Partial<FlightOfferResponse['fare']>,
      minutes: (number | null)[] = [null],
      currency = 'XTS',
    ): FlightOfferResponse => ({
      ...base,
      totalPrice: { ...base.totalPrice, currency },
      fare: { ...base.fare, ...fare },
      slices: minutes.map((durationMinutes) => ({ ...base.slices[0], durationMinutes })),
    });

    it('Price_facet_absent_for_mixed_currencies', () => {
      const offers = [nonstopMorning, withFare(oneStopEvening, {}, [null], 'TND')];
      expect(facetsOf(offers).price).toBeNull();
      expect(facetsOf([nonstopMorning]).price).toBeNull();
      expect(facetsOf([nonstopMorning, oneStopEvening, nonstopEarly]).price).toEqual({
        currency: 'XTS',
        steps: ['99.99', '300', '1000'],
      });
    });

    it('Max_price_compares_decimals_exactly', () => {
      const offers = [nonstopMorning, oneStopEvening, nonstopEarly];
      const facets = facetsOf(offers);
      // 99.99 < 300 < 1000 as decimals: as text, "1000" < "300" < "99.99".
      const upTo300 = { ...noFilters, maxPrice: '300' };
      expect(applyFilters(offers, upTo300).map((o) => o.offerId)).toEqual(['a', 'b']);
      expect(
        applyFilters(offers, { ...noFilters, maxPrice: '99.99' }).map((o) => o.offerId),
      ).toEqual(['b']);
      expect(activeFilterCount(upTo300)).toBe(1);
      expect(filterChips(upTo300, facets).map((c) => c.label.replace(/\s/g, ' '))).toEqual([
        'Up to XTS 300.00',
      ]);
      expect(withoutFilter(upTo300, 'maxPrice', '300')).toEqual(noFilters);
    });

    it('Journey_facet_absent_when_any_duration_unknown', () => {
      const short = withFare(nonstopMorning, {}, [120, 450]);
      const long = withFare(nonstopEarly, {}, [600]);
      expect(facetsOf([short, long]).journey).toEqual({ steps: [450, 600] });
      expect(facetsOf([short, long, withFare(oneStopEvening, {}, [300, null])]).journey).toBeNull();

      const filters = { ...noFilters, maxJourneyMinutes: 450 };
      expect(applyFilters([short, long], filters).map((o) => o.offerId)).toEqual(['a']);
      expect(filterChips(filters, facetsOf([short, long])).map((c) => c.label)).toEqual([
        'Up to 7h 30m',
      ]);
    });

    it('NotStated_never_matches_refundable_or_bag', () => {
      const bag = withFare(nonstopMorning, {
        baggage: {
          cabinBags: 1,
          checkedBags: 1,
          checkedBagMaxWeightKg: 23,
          cabinBagMaxWeightKg: null,
        },
        refund: 'AllowedWithFee',
      });
      const noBag = withFare(oneStopEvening, {
        baggage: {
          cabinBags: 1,
          checkedBags: 0,
          checkedBagMaxWeightKg: null,
          cabinBagMaxWeightKg: null,
        },
        refund: 'NotAllowed',
      });
      const offers = [bag, noBag, nonstopEarly];

      expect(facetsOf(offers).fare).toEqual([
        { value: 'checkedBag', label: 'Checked bag included', count: 1 },
        { value: 'refundable', label: 'Refundable (fees may apply)', count: 1 },
      ]);
      expect(
        applyFilters(offers, { ...noFilters, fare: ['refundable'] }).map((o) => o.offerId),
      ).toEqual(['a']);
      expect(
        applyFilters(offers, { ...noFilters, fare: ['checkedBag'] }).map((o) => o.offerId),
      ).toEqual(['a']);
      expect(facetsOf([nonstopEarly]).fare).toEqual([]);
    });

    it('offers each fare feature any of the flight’s fares states, and shows that fare', () => {
      const saver = withFare(nonstopMorning, { family: 'Saver', refund: 'NotAllowed' }, [135]);
      const option = (
        offerId: string,
        amount: string,
        family: string,
        refund: 'Free' | 'AllowedWithFee',
      ) => ({
        offerId,
        totalPrice: { amount, currency: 'XTS' },
        serviceFee: saver.serviceFee,
        expiresAt: saver.expiresAt,
        fare: { ...saver.fare, family, refund },
      });
      const flight: FlightOfferResponse = {
        ...saver,
        fareOptions: [
          { ...saver, fareOptions: undefined } as never,
          option('a-flexi', '350', 'Flexi', 'AllowedWithFee'),
          option('a-plus', '444', 'Refundable Plus', 'Free'),
        ],
      };

      expect(facetsOf([flight]).fare.map((f) => f.value)).toEqual([
        'refundable',
        'freeCancellation',
      ]);
      const shown = (fare: ('refundable' | 'freeCancellation')[]) =>
        applyFilters([flight], { ...noFilters, fare })[0];
      // The lowest fare that has what was asked: its price is the one shown, never the Saver's.
      expect(shown(['refundable']).totalPrice.amount).toBe('350');
      expect(shown(['freeCancellation']).totalPrice.amount).toBe('444');
      expect(shown([]).totalPrice.amount).toBe('300');
    });

    it('calls best value only what costs no more and takes no longer than the middle result', () => {
      const cheapFast = withFare(oneStopEvening, {}, [120]); // 99.99
      const midSlow = withFare(nonstopMorning, {}, [400]); // 300
      const dearFast = withFare(nonstopEarly, {}, [130]); // 1000
      expect([...bestValueOffers([cheapFast, midSlow, dearFast])]).toEqual(['b']);
      expect(bestValueOffers([cheapFast, midSlow]).size).toBe(0); // too few to compare
      expect(bestValueOffers([cheapFast, midSlow, nonstopEarly]).size).toBe(0); // a time is unknown

      const ids = (order: 'popular' | 'fastest' | 'nonstop') =>
        sortOffers([midSlow, dearFast, cheapFast], order).map((o) => o.offerId);
      expect(ids('popular')).toEqual(['b', 'a', 'c']);
      expect(ids('fastest')).toEqual(['b', 'c', 'a']);
      expect(ids('nonstop')).toEqual(['a', 'c', 'b']);
    });

    it('Carrier_label_falls_back_to_code', () => {
      const names = new Map([['YY', 'Example Air']]);
      const facets = facetsOf([oneStopEvening, nonstopEarly], names);
      expect(facets.carriers.map((c) => c.label)).toEqual(['Example Air (YY)', 'ZZ']);
      expect(
        filterChips({ ...noFilters, carriers: ['YY', 'ZZ'] }, facets, names).map((c) => c.label),
      ).toEqual(['Airline Example Air', 'Airline ZZ']);
    });
  });
});
