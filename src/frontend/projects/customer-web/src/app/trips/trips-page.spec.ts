import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { CustomerSession } from '../customer-session';
import type { OrderResponse } from '@travel-booking/api-client';
import { TripsPage, tripCountdown } from './trips-page';

const order = (id: string, status: string, product = 'Flight') => ({
  orderId: id,
  status,
  createdAt: '2026-10-04T08:00:00+00:00',
  cancellationRequest: null,
  items: [
    {
      itemId: `i-${id}`,
      selectedOfferId: `s-${id}`,
      status,
      agreedPrice: { amount: '122.00', currency: 'XTS' },
      offerExpiresAt: '2026-10-04T09:00:00+00:00',
      priceChangeAccepted: false,
      bookingReference: status === 'Confirmed' ? `REF${id}` : null,
      ticketing: null,
      travellers: null,
      product,
    },
  ],
});

describe('TripsPage', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    document.cookie = 'tb-customer-hint=1; Path=/';
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
    document.cookie = 'tb-customer-hint=; Path=/; Max-Age=0';
  });

  it("lists the customer's trips newest first and loads older ones on request", async () => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(TripsPage);
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await vi.advanceTimersByTimeAsync(0);
    http
      .expectOne((r) => r.url === '/api/v1/orders' && r.params.get('limit') === '20')
      .flush({ orders: [order('A', 'Confirmed', 'Hotel')], nextCursor: 'c1' });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Reference REFA');
    expect(element.querySelector('li.trip a')?.textContent?.trim()).toBe('Hotel stay');
    expect(element.textContent).toContain('Booked 4 October 2026');

    element.querySelector<HTMLButtonElement>('button')!.click();
    await vi.advanceTimersByTimeAsync(0);
    http
      .expectOne((r) => r.url === '/api/v1/orders' && r.params.get('cursor') === 'c1')
      .flush({ orders: [order('B', 'Abandoned')], nextCursor: null });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    // An expired booking is under Cancelled, with its own words.
    expect(element.querySelectorAll('li.trip').length).toBe(1);
    element.querySelector<HTMLInputElement>('input[name="when"][value="cancelled"]')!.click();
    fixture.detectChanges();
    expect(element.querySelectorAll('li.trip').length).toBe(1);
    expect(element.textContent).toContain('Expired: nothing was charged');
    expect(element.querySelector('li.trip .trip-title')?.textContent?.trim()).toBe('Flight');
    expect(element.querySelector('button')).toBeNull(); // the last page
  });

  it('sets each trip as its itinerary and splits upcoming from past trips', async () => {
    vi.setSystemTime(new Date('2026-10-18T10:00:00Z'));
    const segment = (origin: string, destination: string, departs: string, arrives: string) => ({
      origin,
      destination,
      departureLocal: departs,
      arrivalLocal: arrives,
      flightNumber: 'ZZ101',
      marketingCarrier: 'ZZ',
      originTimeZone: null,
      destinationTimeZone: null,
    });
    const roundTrip = order('R', 'Confirmed');
    roundTrip.items[0] = {
      ...roundTrip.items[0],
      flight: {
        adults: 1,
        children: 0,
        infants: 0,
        cabin: 'Economy',
        legs: [
          { segments: [segment('LHR', 'JFK', '2027-02-14T07:05:00', '2027-02-14T10:00:00')] },
          { segments: [segment('JFK', 'LHR', '2027-02-21T19:00:00', '2027-02-22T07:00:00')] },
        ],
      },
    } as (typeof roundTrip.items)[0];
    const pastStay = order('H', 'Confirmed', 'Hotel');
    pastStay.items[0] = {
      ...pastStay.items[0],
      hotel: {
        hotel: 'Harbour View Hotel',
        address: '1 Quay Street',
        checkIn: '2026-09-01',
        checkOut: '2026-09-04',
        nights: 3,
        room: 'Double room',
        board: 'RoomOnly',
      },
    } as (typeof pastStay.items)[0];

    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(TripsPage);
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await vi.advanceTimersByTimeAsync(0);
    http
      .expectOne((r) => r.url === '/api/v1/orders')
      .flush({ orders: [roundTrip, pastStay], nextCursor: null });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const trips = () => [...element.querySelectorAll('li.trip')];

    expect(trips().length).toBe(1);
    const title = trips()[0].querySelector('a')!;
    expect([...title.querySelectorAll('.codes')].map((c) => c.textContent)).toEqual(['LHR', 'JFK']);
    expect(title.querySelector('.visually-hidden')?.textContent).toBe(' to '); // read as "LHR to JFK"
    expect(trips()[0].textContent).toContain('Sun 14 Feb – Sun 21 Feb');
    expect(trips()[0].textContent).toContain('Return');

    element.querySelector<HTMLInputElement>('input[name="when"][value="past"]')!.click();
    fixture.detectChanges();
    expect(trips().length).toBe(1);
    expect(trips()[0].querySelector('a')?.textContent?.trim()).toBe('Harbour View Hotel');
    expect(trips()[0].textContent).toContain('Tue 1 Sept – Fri 4 Sept');
  });

  // CUS-17: the product as an icon with a text alternative, and the status in its tone.
  it('marks each trip with its product and tones its status', async () => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(TripsPage);
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await vi.advanceTimersByTimeAsync(0);
    http
      .expectOne((r) => r.url === '/api/v1/orders')
      .flush({
        orders: [
          order('A', 'Confirmed', 'Hotel'),
          order('B', 'Pending'),
          order('C', 'Failed'),
          order('D', 'Abandoned'),
          order('E', 'Cancelled', 'Hotel'),
          order('F', 'AwaitingPayment'),
        ],
        nextCursor: null,
      });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const shown = () => [...element.querySelectorAll('li.trip')];
    const live = shown(); // upcoming: A, B, F
    element.querySelector<HTMLInputElement>('input[name="when"][value="cancelled"]')!.click();
    fixture.detectChanges();
    const ended = shown(); // cancelled: C, D, E
    const trips = [...live.slice(0, 2), ...ended, live[2]];

    const products = trips.map((trip) => trip.querySelector('.trip-product')!);
    expect(products.map((p) => p.querySelector('.visually-hidden')?.textContent)).toEqual([
      'Hotel',
      'Flight',
      'Flight',
      'Flight',
      'Hotel',
      'Flight',
    ]);
    for (const product of products) {
      expect(product.querySelector('svg')?.getAttribute('aria-hidden')).toBe('true');
    }
    const icon = (product: Element) => product.querySelector('svg')!.innerHTML;
    expect(icon(products[0])).not.toBe(icon(products[1])); // the bed, the plane
    expect(icon(products[0])).toBe(icon(products[4]));

    const badges = trips.map((trip) => trip.querySelector('.badge')!);
    expect(badges.every((badge) => badge.classList.contains('badge'))).toBe(true);
    expect(badges[0].classList).toContain('badge-success');
    expect(badges[1].classList).toContain('badge-info');
    for (const ended of badges.slice(2, 5)) {
      expect(ended.classList).toContain('badge-muted');
    }
    expect(badges[5].classList).toContain('badge-attention'); // it waits for the customer
  });

  // CUS-17: an empty tab with older pages still to load says so, with the button to load them right below.
  it('says a tab is empty only in the latest bookings while older pages remain', async () => {
    vi.setSystemTime(new Date('2026-10-18T10:00:00Z'));
    const pastStay = order('H', 'Confirmed', 'Hotel');
    pastStay.items[0] = {
      ...pastStay.items[0],
      hotel: {
        hotel: 'Harbour View Hotel',
        address: '1 Quay Street',
        checkIn: '2026-09-01',
        checkOut: '2026-09-04',
        nights: 3,
        room: 'Double room',
        board: 'RoomOnly',
      },
    } as (typeof pastStay.items)[0];
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(TripsPage);
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await vi.advanceTimersByTimeAsync(0);
    http
      .expectOne((r) => r.url === '/api/v1/orders')
      .flush({ orders: [pastStay], nextCursor: 'c1' });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    const empty = element.querySelector('p.state')!;
    expect(empty.textContent?.trim()).toBe('No upcoming trips in your latest bookings.');
    expect(element.querySelector('ul.trip-list')).toBeNull();
    const more = empty.nextElementSibling as HTMLButtonElement;
    expect(more.tagName).toBe('BUTTON');
    expect(more.textContent?.trim()).toBe('Show older trips');

    more.click();
    await vi.advanceTimersByTimeAsync(0);
    http
      .expectOne((r) => r.url === '/api/v1/orders' && r.params.get('cursor') === 'c1')
      .flush({ orders: [], nextCursor: null });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(element.querySelector('p.state')?.textContent?.trim()).toBe('No upcoming trips.');
    expect(element.querySelector('button.btn-outline')).toBeNull();
  });

  // BUG-003: signing out (from the header) takes the customer's trips off the screen at once.
  it('drops the trips from the screen when the customer signs out', async () => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(TripsPage);
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await vi.advanceTimersByTimeAsync(0);
    http
      .expectOne((r) => r.url === '/api/v1/orders')
      .flush({ orders: [order('A', 'Confirmed')], nextCursor: null });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Reference REFA');

    const signedOut = TestBed.inject(CustomerSession).signOut();
    http
      .expectOne('/api/v1/session/sign-out')
      .flush(null, { status: 204, statusText: 'No Content' });
    // ADR 0052: then whether to continue at the tenant (not without one: the page stays).
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne('/api/v1/session/sign-in-options').flush({ available: false });
    await signedOut;
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    expect(element.textContent).not.toContain('REFA');
    expect(element.querySelectorAll('li.trip').length).toBe(0);
    expect(element.textContent).toContain('Sign in to see your trips.');
  });

  it('never tells a signed-in customer to sign in because the session could not be read (F-155)', async () => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(TripsPage);
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne('/api/v1/session').flush(null, { status: 429, statusText: 'Too Many Requests' });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent;
    expect(text).toContain('We could not load your trips.');
    expect(text).not.toContain('Sign in to see your trips.');
  });
});

describe('tripCountdown', () => {
  const stay = (checkIn: string, status = 'Confirmed') =>
    ({ status, items: [{ hotel: { checkIn } }] }) as unknown as OrderResponse;

  it.each([
    ['2027-01-12', 'Confirmed', 'In 11 days'],
    ['2027-01-02', 'AwaitingPayment', 'Tomorrow'],
    ['2027-01-01', 'Confirmed', 'Today'],
    ['2026-12-31', 'Confirmed', null], // started already
    ['2027-01-12', 'Cancelled', null],
  ])('Counts_to_%s_for_a_%s_trip', (checkIn, status, expected) => {
    expect(tripCountdown(stay(checkIn, status), '2027-01-01')).toBe(expected);
  });

  it('Says_nothing_without_dates', () => {
    expect(
      tripCountdown({ status: 'Confirmed', items: [] } as unknown as OrderResponse, '2027-01-01'),
    ).toBeNull();
  });
});
