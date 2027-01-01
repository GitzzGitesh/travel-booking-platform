import type { FlightFareResponse } from '@travel-booking/api-client';
import {
  bookedFlight,
  fareSummary,
  formatDuration,
  formatMoney,
  instantDate,
  localDate,
  localTime,
} from './flight-format';

describe('flight formatting', () => {
  it('names the airline before the flight number, or shows the number alone for an unknown airline (F-135)', () => {
    expect(bookedFlight({ flightNumber: 'TU712', marketingCarrierName: 'Tunisair' })).toBe(
      'Tunisair TU712',
    );
    expect(bookedFlight({ flightNumber: 'ZZ202', marketingCarrierName: null })).toBe('ZZ202');
    expect(bookedFlight({ flightNumber: 'ZZ202', marketingCarrierName: '  ' })).toBe('ZZ202');
    expect(bookedFlight({ flightNumber: 'ZZ202' })).toBe('ZZ202');
  });

  it('formats money from the string amount without float rounding', () => {
    expect(formatMoney({ amount: '1234.5', currency: 'EUR' }, 'en-GB')).toBe('€1,234.50');
    expect(formatMoney({ amount: '0.1', currency: 'EUR' }, 'en-GB')).toBe('€0.10');
    expect(formatMoney({ amount: '12345678901234567.89', currency: 'EUR' }, 'en-GB')).toBe(
      '€12,345,678,901,234,567.89',
    );
  });

  it('formats in British English by default, whatever the browser language', () => {
    expect(formatMoney({ amount: '540.00', currency: 'TND' })).toBe('TND 540.000'); // the dinar has three decimals; Intl puts a no-break space after the code
    expect(formatMoney({ amount: '1249.5', currency: 'EUR' })).toBe('€1,249.50');
    expect(localDate('2027-02-14T23:55:00')).toBe('Sun 14 Feb');
  });

  it('shows local airport times without any time-zone conversion', () => {
    expect(localTime('2027-02-14T23:55:00')).toBe('23:55');
    expect(localDate('2027-02-14T23:55:00', 'en-GB')).toBe('Sun 14 Feb');
  });

  it('formats an instant as a British English date', () => {
    expect(instantDate('2026-10-04T08:00:00+00:00')).toBe('4 October 2026');
  });

  it('formats flying time in hours and minutes', () => {
    expect(formatDuration(475)).toBe('7h 55m');
    expect(formatDuration(60)).toBe('1h');
    expect(formatDuration(45)).toBe('45m');
  });

  const notStated: FlightFareResponse = {
    priceBreakdown: null,
    validatingCarrier: null,
    baggage: null,
    refund: 'NotStated',
    change: 'NotStated',
    ticketingDeadline: null,
  };

  it('summarises what the fare includes, from what the supplier states', () => {
    expect(
      fareSummary({
        ...notStated,
        baggage: {
          checkedBags: 1,
          cabinBags: 1,
          checkedBagMaxWeightKg: 23,
          cabinBagMaxWeightKg: null,
        },
        refund: 'AllowedWithFee',
        change: 'Free',
      }),
    ).toEqual(['1 checked bag (23 kg)', 'Refundable with a fee', 'Free changes']);
    expect(
      fareSummary({
        ...notStated,
        baggage: {
          checkedBags: 0,
          cabinBags: 1,
          checkedBagMaxWeightKg: null,
          cabinBagMaxWeightKg: null,
        },
        refund: 'NotAllowed',
      }),
    ).toEqual(['No checked bag', 'Non-refundable']);
  });

  it('says nothing about a fare the supplier said nothing about', () => {
    expect(fareSummary(notStated)).toEqual([]);
  });
});
