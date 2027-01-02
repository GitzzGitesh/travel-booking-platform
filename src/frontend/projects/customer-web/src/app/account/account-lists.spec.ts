import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { computed, signal, type Type } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { FlightOfferResponse, OrderResponse } from '@travel-booking/api-client';
import { CustomerSession } from '../customer-session';
import { ManageBooking } from '../booking/manage-booking';
import { refundSteps } from '../booking/refund-steps';
import { WalletShare } from '../booking/wallet-share';
import { installDialogShim } from '../ui/dialog.testing';
import { noticesOf } from './notices';
import { NotificationsPage } from './notifications-page';
import { PriceAlertsPage } from './price-alerts-page';
import { WalletPage } from './wallet-page';
import { WishHeart } from './wish-heart';
import { flightWish, type WishEntry } from './wishlist';
import { WishlistPage } from './wishlist-page';

const me = '/api/v1/customers/me';
const tnd = (amount: string) => ({ amount, currency: 'TND' });

const offer = {
  offerId: 'o1',
  totalPrice: tnd('400'),
  fare: { family: 'Light' },
  slices: [
    {
      segments: [
        {
          flightNumber: 'TU716',
          origin: 'TUN',
          destination: 'CDG',
          departureLocal: '2099-02-14T08:00:00',
          arrivalLocal: '2099-02-14T10:30:00',
        },
      ],
    },
  ],
} as unknown as FlightOfferResponse;
const search = { origin: 'TUN', destination: 'CDG', departureDate: '2099-02-14', adults: 2 };
const wish = flightWish(offer, search);

const saved = {
  itemId: 'i1',
  ...wish,
  price: tnd('400'),
  savedAt: '2026-12-30T10:00:00+00:00',
};

const order = (status: string, more: Partial<OrderResponse> = {}): OrderResponse =>
  ({
    orderId: 'order-1',
    status,
    createdAt: '2026-12-30T10:00:00+00:00',
    cancellationRequest: null,
    refunds: [],
    items: [{ flight: { legs: [{ segments: [{ origin: 'TUN', destination: 'CDG' }] }] } }],
    ...more,
  }) as unknown as OrderResponse;

describe('Account lists', () => {
  let http: HttpTestingController;
  const session = signal<{ kind: string }>({ kind: 'signed-in' });
  const openSignIn = vi.fn();

  beforeEach(() => {
    installDialogShim();
    session.set({ kind: 'signed-in' });
    openSignIn.mockClear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: CustomerSession,
          useValue: {
            state: session,
            signedIn: computed(() => session().kind === 'signed-in'),
            load: () => Promise.resolve(),
            openSignIn,
          },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  async function open<T>(page: Type<T>, inputs: Record<string, unknown> = {}) {
    const fixture = TestBed.createComponent(page);
    for (const [name, value] of Object.entries(inputs)) {
      fixture.componentRef.setInput(name, value);
    }
    fixture.autoDetectChanges();
    await settle(fixture);
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  async function settle(fixture: ComponentFixture<unknown>): Promise<void> {
    for (let i = 0; i < 4; i++) {
      await new Promise((resolve) => setTimeout(resolve));
      fixture.detectChanges();
    }
  }

  const button = (element: HTMLElement, text: string) =>
    [...element.querySelectorAll('button')].find((b) => b.textContent?.includes(text))!;

  it('saves a result with the price shown, and takes it off again', async () => {
    const { fixture, element } = await open(WishHeart, { entry: wish satisfies WishEntry });
    http.expectOne(`${me}/wishlist`).flush({ items: [], maxItems: 50 });
    await settle(fixture);
    const heart = element.querySelector('button')!;
    expect(heart.getAttribute('aria-pressed')).toBe('false');

    heart.click();
    await settle(fixture);
    const save = http.expectOne((r) => r.method === 'PUT');
    expect(save.request.body).toMatchObject({
      product: 'Flight',
      matchKey: 'TU716@2099-02-14T08:00|Light',
      search: 'from=TUN&to=CDG&depart=2099-02-14&adults=2',
      priceAmount: '400',
    });
    save.flush(saved);
    await settle(fixture);
    expect(heart.getAttribute('aria-pressed')).toBe('true');

    heart.click();
    await settle(fixture);
    http.expectOne({ method: 'DELETE', url: `${me}/wishlist/i1` }).flush(null);
    await settle(fixture);
    expect(heart.getAttribute('aria-pressed')).toBe('false');
  });

  it('opens the sign-in from a heart when signed out', async () => {
    session.set({ kind: 'signed-out' });
    const { element } = await open(WishHeart, { entry: wish });
    element.querySelector('button')!.click();
    expect(openSignIn).toHaveBeenCalled();
  });

  it('shows the price when saved beside the price now, and a link back to the same search', async () => {
    const { fixture, element } = await open(WishlistPage);
    http.expectOne(`${me}/wishlist`).flush({ items: [saved], maxItems: 50 });
    await settle(fixture);
    const again = http.expectOne('/api/v1/flights/searches');
    expect(again.request.body).toMatchObject({ origin: 'TUN', adults: 2, cabin: 'Economy' });
    again.flush({ searchId: 's', offers: [{ ...offer, totalPrice: tnd('350') }] });
    await settle(fixture);

    expect(element.textContent).toContain('400');
    expect(element.textContent).toContain('350');
    expect(element.textContent).toContain('Lower');
    const book = [...element.querySelectorAll('a')].find((a) =>
      a.textContent?.includes('Book now'),
    );
    expect(book?.getAttribute('href')).toBe('/?from=TUN&to=CDG&depart=2099-02-14&adults=2');
  });

  it('says when a saved flight is no longer sold, and never searches for one that has left', async () => {
    const past = { ...saved, itemId: 'i2', search: 'from=TUN&to=CDG&depart=2020-01-01' };
    const { fixture, element } = await open(WishlistPage);
    http.expectOne(`${me}/wishlist`).flush({ items: [saved, past], maxItems: 50 });
    await settle(fixture);
    http.expectOne('/api/v1/flights/searches').flush({ searchId: 's', offers: [] });
    await settle(fixture);
    expect(element.textContent).toContain('Not offered any more');
    expect(element.textContent).toContain('The date has passed');
  });

  it('marks an alert as reached only at or below the price asked for', async () => {
    const alert = (id: string, target: string) => ({
      alertId: id,
      origin: 'TUN',
      destination: 'CDG',
      departureDate: '2099-02-14',
      returnDate: null,
      startPrice: tnd('400'),
      targetPrice: tnd(target),
      createdAt: '2026-12-30T10:00:00+00:00',
    });
    const { fixture, element } = await open(PriceAlertsPage);
    http
      .expectOne(`${me}/price-alerts`)
      .flush({ alerts: [alert('a1', '350'), alert('a2', '349.9')], maxAlerts: 10 });
    await settle(fixture);
    for (let i = 0; i < 2; i++) {
      http
        .expectOne('/api/v1/flights/date-fares')
        .flush({ dates: [{ departureDate: '2099-02-14', fromPrice: tnd('350.000') }] });
      await settle(fixture);
    }
    const badges = [...element.querySelectorAll('.act .badge')].map((b) => b.textContent?.trim());
    expect(badges).toEqual(['Price reached', 'Watching']);
  });

  it('tells what our team changed on a booking, and a later change is a new notice', () => {
    const refund = (status: string) => ({
      refundId: 'r1',
      status,
      openedAt: '2026-12-31T10:00:00+00:00',
      refundedAt: null,
      amount: tnd('100'),
      itemIds: [],
    });
    const titles = (o: OrderResponse) => noticesOf(o).map((n) => n.title);
    expect(titles(order('Confirmed'))).toEqual(['Booking confirmed']);
    expect(titles(order('AwaitingPayment'))).toEqual([]);
    expect(titles(order('Cancelled', { refunds: [refund('Processing')] }))).toEqual([
      'Refund on its way',
      'Booking cancelled',
    ]);
    expect(noticesOf(order('Cancelled', { refunds: [refund('Processing')] }))[0].key).not.toBe(
      noticesOf(order('Cancelled', { refunds: [refund('Refunded')] }))[0].key,
    );
  });

  it('counts unread notices and marks them all as read', async () => {
    const { fixture, element } = await open(NotificationsPage);
    http
      .expectOne((r) => r.url === '/api/v1/orders')
      .flush({ orders: [order('Confirmed')], nextCursor: null });
    http.expectOne(`${me}/read-notices`).flush({ keys: [] });
    await settle(fixture);
    expect(element.querySelectorAll('.unread').length).toBe(1);

    button(element, 'Mark all as read').click();
    await settle(fixture);
    const read = http.expectOne((r) => r.method === 'PUT');
    expect(read.request.body).toEqual({ keys: ['booking:order-1:Confirmed'] });
    read.flush(null);
    await settle(fixture);
    expect(element.querySelectorAll('.unread').length).toBe(0);

    button(element, 'Schedule changes').click();
    await settle(fixture);
    expect(element.textContent).toContain('Check your flight times with the airline');
  });

  it('shows no wallet, and no way to use one, where wallets are not offered', async () => {
    const none = { available: false, balance: null, entries: [], share: null };
    const page = await open(WalletPage);
    http.expectOne(`${me}/wallet`).flush(none);
    await settle(page.fixture);
    expect(page.element.textContent).toContain('The wallet is not open yet');
    expect(page.element.textContent).not.toContain('Your balance');

    const share = await open(WalletShare, { total: tnd('100') });
    http.expectOne((r) => r.url === `${me}/wallet`).flush(none);
    await settle(share.fixture);
    expect(share.element.querySelector('input')).toBeNull();
  });

  it('previews the share the server worked out, and says the card still pays in full', async () => {
    const { fixture, element } = await open(WalletShare, { total: tnd('100') });
    http
      .expectOne((r) => r.url === `${me}/wallet` && r.params.get('total') === '100')
      .flush({
        available: true,
        balance: tnd('30'),
        entries: [],
        share: { fromWallet: tnd('30'), fromCard: tnd('70') },
      });
    await settle(fixture);
    const box = element.querySelector('input')!;
    expect(box.checked).toBe(false);
    box.click();
    await settle(fixture);
    expect(element.textContent).toContain('70');
    expect(element.textContent).toMatch(/Your card pays the full\s+.*100/);
  });

  it('writes a change request as an email naming the booking', async () => {
    const { fixture, element } = await open(ManageBooking, {
      orderId: 'order-1',
      reference: 'ABC123',
    });
    button(element, 'Change dates').click();
    await settle(fixture);
    expect(button(element, 'Write the email').disabled).toBe(true);
    const date = element.querySelector<HTMLInputElement>('input[type=date]')!;
    date.value = '2099-03-01';
    date.dispatchEvent(new Event('input'));
    await settle(fixture);
    const href = decodeURIComponent(
      element.querySelector<HTMLAnchorElement>('a[href^="mailto:"]')!.href,
    );
    expect(href).toContain('Date change for booking ABC123');
    expect(href).toContain('New departure date: 2099-03-01');
  });

  it('draws a refund as far as it has come', () => {
    const states = (status: string) =>
      refundSteps({
        refundId: 'r',
        status,
        openedAt: '2026-12-31T10:00:00+00:00',
        refundedAt: null,
        amount: null,
        itemIds: [],
      }).map((step) => step.state);
    expect(states('Processing')).toEqual(['done', 'now', 'later']);
    expect(states('Refunded')).toEqual(['done', 'done', 'done']);
    expect(states('NoRefund')).toEqual(['done', 'done']);
  });
});
