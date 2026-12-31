import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { PLATFORM_ID } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { ItineraryPage } from './itinerary-page';

const orderId = '3f0c6b9e-1d2a-4c55-9f86-000000000002';
const amount = (value: string) => ({ amount: value, currency: 'XTS' });
const item = (changes: object) => ({
  itemId: 'i1',
  selectedOfferId: 's1',
  status: 'Confirmed',
  agreedPrice: amount('122.00'),
  offerExpiresAt: '2026-10-04T09:00:00+00:00',
  priceChangeAccepted: false,
  bookingReference: 'MOCK42',
  ticketing: null,
  travellers: null,
  ticketNumbers: [],
  priceBreakdown: { fare: amount('117.00'), serviceFee: amount('5.00'), total: amount('122.00') },
  ...changes,
});
const flight = item({
  product: 'Flight',
  ticketNumbers: ['0001234567890'],
  flight: {
    cabin: 'Economy',
    adults: 1,
    children: 0,
    infants: 0,
    legs: [
      {
        segments: [
          {
            marketingCarrier: 'ZZ',
            flightNumber: 'ZZ202',
            origin: 'LHR',
            destination: 'JFK',
            departureLocal: '2026-10-19T07:05:00',
            arrivalLocal: '2026-10-19T09:20:00',
            originTimeZone: 'Europe/London',
            destinationTimeZone: null,
          },
        ],
      },
    ],
  },
});
const hotel = item({
  itemId: 'i2',
  product: 'Hotel',
  bookingReference: 'MH1234',
  cancellation: { refundable: false, freeCancellationUntil: null, penaltyAfterDeadline: null },
  hotel: {
    hotel: 'Mock Central Hotel',
    address: '1 Mock Street',
    checkIn: '2026-11-10',
    checkOut: '2026-11-13',
    nights: 3,
    room: 'Double room',
    board: 'Breakfast',
  },
});

describe('ItineraryPage', () => {
  let http: HttpTestingController;

  function configure(platform = 'browser') {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: PLATFORM_ID, useValue: platform },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ orderId }) } },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
  }

  beforeEach(() => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    document.cookie = 'tb-customer-hint=1; Path=/';
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
    vi.restoreAllMocks();
    document.cookie = 'tb-customer-hint=; Path=/; Max-Age=0';
  });

  async function settle() {
    await vi.advanceTimersByTimeAsync(0);
  }

  async function ready(items: object[], status = 'Confirmed') {
    configure();
    const fixture = TestBed.createComponent(ItineraryPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}`).flush({
      orderId,
      status,
      createdAt: '2026-10-04T08:00:00+00:00',
      items,
      cancellationRequest: null,
    });
    await settle();
    return fixture;
  }

  it('renders the flights in local times with their zones, the tickets, the stay and the names only', async () => {
    const fixture = await ready([flight, hotel]);
    const travellers = http.expectOne(`/api/v1/orders/${orderId}/travellers`);
    travellers.flush({
      contact: { email: 'ada@example.com', phone: '+447700900123' },
      travellers: [
        { position: 1, givenNames: 'George', surname: 'Testperson', type: 'Adult' },
        { position: 0, givenNames: 'Ada', surname: 'Testperson', type: 'Adult' },
      ],
    });
    await settle();
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent!.replace(/\s+/g, ' ');
    expect(text).toContain('MOCK42');
    expect(text).toContain('Flight ZZ202');
    expect(text).toContain('LHR to JFK');
    expect(text).toMatch(/Departs .*, 07:05 \(Europe\/London\)/);
    expect(text).toMatch(/Arrives .*, 09:20 \(local time\)/);
    expect(text).toContain('0001234567890');
    expect(text).toContain('Economy');
    expect(text).toContain('Mock Central Hotel, 1 Mock Street');
    expect(text).toContain('(3 nights)');
    expect(text).toContain('This rate is non-refundable');
    expect(text).toMatch(/Travellers ?Ada Testperson ?George Testperson/);
    expect(text).not.toContain('ada@example.com'); // names only
    expect(text).toContain('Total');
  });

  it('names the airline before the flight number, or shows the code alone (F-135)', async () => {
    const segment = (flightNumber: string, marketingCarrierName: string | null) => ({
      marketingCarrier: flightNumber.slice(0, 2),
      marketingCarrierName,
      flightNumber,
      origin: 'TUN',
      destination: 'CDG',
      departureLocal: '2026-10-19T07:05:00',
      arrivalLocal: '2026-10-19T09:20:00',
      originTimeZone: null,
      destinationTimeZone: null,
    });
    const named = item({
      product: 'Flight',
      flight: {
        cabin: 'Economy',
        adults: 1,
        children: 0,
        infants: 0,
        legs: [{ segments: [segment('TU712', 'Tunisair'), segment('ZZ202', null)] }],
      },
    });
    const fixture = await ready([named]);
    http.expectOne(`/api/v1/orders/${orderId}/travellers`).flush({ contact: {}, travellers: [] });
    await settle();
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent!.replace(/\s+/g, ' ');
    expect(text).toContain('Flight Tunisair TU712');
    expect(text).toContain('Flight ZZ202'); // an airline outside our data: its code, never a blank
  });

  it('shows nothing booked before the booking is confirmed', async () => {
    const fixture = await ready(
      [item({ product: 'Flight', status: 'PendingConfirmation' })],
      'Pending',
    );
    fixture.detectChanges();

    expect((fixture.nativeElement as HTMLElement).textContent).toContain(
      'Your itinerary is ready once your booking is confirmed.',
    );
  });

  it('prints in the browser', async () => {
    const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    const fixture = await ready([hotel]);
    http.expectOne(`/api/v1/orders/${orderId}/travellers`).flush({ contact: {}, travellers: [] });
    await settle();
    fixture.detectChanges();

    const button = [...(fixture.nativeElement as HTMLElement).querySelectorAll('button')].find(
      (b) => b.textContent?.trim() === 'Print',
    )!;
    button.click();

    expect(print).toHaveBeenCalledTimes(1);
  });

  it('never prints on the server', () => {
    const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    configure('server');
    const page = TestBed.createComponent(ItineraryPage).componentInstance as unknown as {
      print(): void;
    };

    page.print();

    expect(print).not.toHaveBeenCalled();
  });
});
