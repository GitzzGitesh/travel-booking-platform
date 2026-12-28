import { type ComponentFixture, TestBed } from '@angular/core/testing';
import type { FlightOfferResponse, FlightSegmentResponse } from '@travel-booking/api-client';
import { installDialogShim } from '../ui/dialog.testing';
import { FlightResults } from './flight-results';

function segment(overrides: Partial<FlightSegmentResponse>): FlightSegmentResponse {
  return {
    marketingCarrier: 'TU',
    flightNumber: 'TU710',
    origin: 'TUN',
    destination: 'CDG',
    departureLocal: '2027-02-14T07:05:00',
    arrivalLocal: '2027-02-14T09:20:00',
    operatingCarrier: null,
    durationMinutes: 135,
    originTimeZone: 'Africa/Tunis',
    destinationTimeZone: 'Europe/Paris',
    ...overrides,
  };
}

function offer(
  id: string,
  amount: string,
  segments: FlightSegmentResponse[],
  durationMinutes: number | null,
): FlightOfferResponse {
  return {
    offerId: id,
    totalPrice: { amount, currency: 'TND' },
    expiresAt: '2027-01-15T09:30:00+00:00',
    serviceFee: { amount: '0', currency: 'TND' },
    fare: {
      priceBreakdown: null,
      validatingCarrier: null,
      baggage: null,
      refund: 'NotStated',
      change: 'NotStated',
      ticketingDeadline: null,
    },
    slices: [{ segments, durationMinutes }],
  };
}

describe('FlightResults', () => {
  let fixture: ComponentFixture<FlightResults>;
  let element: HTMLElement;

  const offers = [
    offer('tunisair', '540.000', [segment({ operatingCarrier: 'BJ' })], 135),
    offer(
      'unknown',
      '410.500',
      [
        segment({ marketingCarrier: 'ZZ', flightNumber: 'ZZ1', destination: 'FCO' }),
        segment({ marketingCarrier: 'ZZ', flightNumber: 'ZZ2', origin: 'FCO' }),
      ],
      330,
    ),
  ];

  beforeEach(async () => {
    installDialogShim();
    await TestBed.configureTestingModule({ imports: [FlightResults] }).compileComponents();
    fixture = TestBed.createComponent(FlightResults);
    element = fixture.nativeElement as HTMLElement;
    fixture.componentRef.setInput('offers', offers);
    fixture.componentRef.setInput(
      'airlines',
      new Map([
        ['TU', 'Tunisair'],
        ['BJ', 'Nouvelair'],
      ]),
    );
    await fixture.whenStable();
  });

  const card = (id: number) => element.querySelectorAll<HTMLElement>('.offer')[id];
  const sidebar = () => element.querySelector<HTMLElement>('.sidebar')!;

  it('names known airlines beside the code badge, operated-by included, and falls back to the code', () => {
    // Cheapest first: the ZZ connection, then Tunisair.
    const unknown = card(0);
    const tunisair = card(1);
    expect(tunisair.querySelector('.carrier-name')!.textContent!.trim()).toBe('Tunisair');
    expect(tunisair.querySelector('.carrier-name')!.classList).not.toContain('visually-hidden');
    expect(tunisair.textContent).toContain('operated by Nouvelair');

    // An unknown carrier reads as its code (the badge already shows it, so the text is for screen readers only).
    expect(unknown.querySelector('.carrier-name')!.textContent!.trim()).toBe('ZZ');
    expect(unknown.querySelector('.carrier-name')!.classList).toContain('visually-hidden');
  });

  it('shows the journey time of a connection', () => {
    expect(card(0).textContent).toContain('1 stop via FCO · 5h 30m');
    expect(card(1).textContent).toContain('Nonstop · 2h 15m');
  });

  it('filters by airline name, maximum price and journey time, with chips', async () => {
    expect(sidebar().textContent).toContain('Tunisair (TU)');
    expect(sidebar().textContent).toContain('ZZ');
    expect(sidebar().textContent).not.toContain('By airline code');

    const price = sidebar().querySelector<HTMLInputElement>('#side-filters-maxPrice')!;
    expect(element.querySelector('label[for="side-filters-maxPrice"]')!.textContent).toContain(
      'Maximum price',
    );
    expect(price.getAttribute('aria-valuetext')).toBe('Any price');
    price.value = '0';
    price.dispatchEvent(new Event('input'));
    await fixture.whenStable();

    expect(element.querySelectorAll('.offer')).toHaveLength(1);
    const chip = element.querySelector('[aria-label="Active filters"]')!.textContent!;
    expect(chip.replace(/\s+/g, ' ')).toContain('Up to TND 410.500');
    expect(price.getAttribute('aria-valuetext')!.replace(/\s/g, ' ')).toBe('Up to TND 410.500');

    const journey = sidebar().querySelector<HTMLInputElement>('#side-filters-maxJourneyMinutes')!;
    expect(journey.getAttribute('aria-valuetext')).toBe('Any length');
    journey.value = '0';
    journey.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    // 410.500 takes 5h 30m; at most 2h 15m and 410.500 leaves nothing.
    expect(element.querySelectorAll('.offer')).toHaveLength(0);
    expect(element.textContent).toContain('Up to 2h 15m');
  });
});
