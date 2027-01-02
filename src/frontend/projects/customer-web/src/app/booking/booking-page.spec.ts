import { installDialogShim } from '../ui/dialog.testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { FormControl, FormGroup } from '@angular/forms';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { CustomerSession } from '../customer-session';
import { BookingPage, ageForType, nationalNumber } from './booking-page';
import { STRIPE_JS, minorUnits, type StripeJs } from './stripe';

const orderId = '3f0c6b9e-1d2a-4c55-9f86-000000000001';
const order = (status: string) => ({
  orderId,
  status,
  createdAt: '2026-10-04T08:00:00+00:00',
  items: [
    {
      itemId: 'i1',
      selectedOfferId: 's1',
      status: status === 'Confirmed' ? 'Confirmed' : 'Created',
      agreedPrice: { amount: '122.00', currency: 'XTS' },
      offerExpiresAt: '2026-10-04T09:00:00+00:00',
      priceChangeAccepted: false,
      bookingReference: status === 'Confirmed' ? 'MOCK42' : null,
      ticketing: null,
      travellers: { adults: 1, children: 0, infants: 0, documentsRequired: false },
      priceBreakdown: {
        fare: { amount: '117.00', currency: 'XTS' },
        serviceFee: { amount: '5.00', currency: 'XTS' },
        total: { amount: '122.00', currency: 'XTS' },
      },
    },
  ],
});
const entry = {
  mode: 'Test',
  testMethods: [
    { token: 'pm_mock_approved', label: 'Test payment: approved' },
    { token: 'pm_mock_declined', label: 'Test payment: declined' },
  ],
  currencies: [{ code: 'XTS', minorUnitDigits: 2 }],
};

/** A synthetic passport: every flight traveller needs one. */
const passport = { documentNumber: 'X1234567', expiryDate: '2035-01-31', nationality: 'TN' };

describe('BookingPage', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    document.cookie = 'tb-customer-hint=1; Path=/';
  });

  afterEach(() => {
    // The wallet beside the payment never holds it up (account-lists.spec.ts); none here.
    http.match((r) => r.url === '/api/v1/customers/me/wallet');
    http.verify();
    vi.useRealTimers();
    document.cookie = 'tb-customer-hint=; Path=/; Max-Age=0';
    sessionStorage.clear();
  });

  async function settle() {
    await vi.advanceTimersByTimeAsync(0);
  }

  /** The account's profile and saved travellers, read for the travellers step (CUS-21, CUS-22): none here. */
  function noAccount() {
    http.expectOne('/api/v1/customers/me/profile').flush({
      displayName: null,
      contactEmail: null,
      contactPhone: null,
      updatedAt: null,
    });
    http
      .expectOne('/api/v1/customers/me/travellers')
      .flush({ consentWording: { version: 'v', text: 't' }, maxTravellers: 9, travellers: [] });
  }

  /** Once booked, the confirmation reads the travellers' names, as a reload does. */
  function bookedNames() {
    http.expectOne(`/api/v1/orders/${orderId}/travellers`).flush({
      contact: {},
      travellers: [{ position: 0, givenNames: 'Ada', surname: 'Testperson', type: 'Adult' }],
    });
  }

  async function atPayment(
    entryBody: object = entry,
    stripe?: StripeJs,
    loaded: object = order('AwaitingPayment'),
  ) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ orderId }) } },
        },
        ...(stripe ? [{ provide: STRIPE_JS, useValue: () => Promise.resolve(stripe) }] : []),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(BookingPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}`).flush(loaded);
    await settle();
    noAccount();
    await settle();
    fixture.detectChanges();
    const page = fixture.componentInstance as unknown as {
      travellers: { at(i: number): { patchValue(v: object): void } };
      contact: { setValue(v: object): void };
      saveTravellers(): Promise<void>;
      pay(): Promise<void>;
      acceptPrice(): Promise<void>;
      paymentMethod: { setValue(v: string): void };
    };
    page.travellers.at(0).patchValue({
      givenNames: 'Ada',
      surname: 'Testperson',
      dateOfBirth: '1990-05-17',
      gender: 'Female',
      ...passport,
    });
    page.contact.setValue({ email: 'ada@example.com', phone: '+447700900123' });
    const saving = page.saveTravellers();
    await settle();
    const saved = http.expectOne(`/api/v1/orders/${orderId}/travellers`);
    expect(saved.request.body.travellers[0]).toEqual({
      type: 'Adult',
      givenNames: 'Ada',
      surname: 'Testperson',
      dateOfBirth: '1990-05-17',
      gender: 'Female',
    });
    saved.flush({ contact: {}, travellers: [] });
    await settle();
    http.expectOne('/api/v1/payments/entry').flush(entryBody);
    await saving;
    await settle(); // the payment step renders (and mounts the card component, for card entry)
    return { fixture, page };
  }

  it('repeats a payment whose outcome is pending with the same key, never a second payment', async () => {
    const { page } = await atPayment();

    const paying = page.pay();
    await settle();
    const first = http.expectOne(`/api/v1/orders/${orderId}/checkout`);
    const key = first.request.headers.get('Idempotency-Key');
    expect(first.request.body).toEqual({ paymentMethodToken: 'pm_mock_approved' });
    first.flush({
      orderId,
      outcome: 'PaymentPending',
      payment: 'Pending',
      customerAction: null,
      order: null,
    });
    await vi.advanceTimersByTimeAsync(3000);
    const again = http.expectOne(`/api/v1/orders/${orderId}/checkout`);
    expect(again.request.headers.get('Idempotency-Key')).toBe(key);
    again.flush({
      orderId,
      outcome: 'Booked',
      payment: 'Accepted',
      customerAction: null,
      order: order('Confirmed'),
    });
    await paying;
    bookedNames();
  });

  const checkoutUrl = `/api/v1/orders/${orderId}/checkout`;
  const answer = (outcome: string, status = 'AwaitingPayment') => ({
    orderId,
    outcome,
    payment: outcome,
    customerAction: null,
    order: order(status),
  });

  it('sends one attempt for a double click', async () => {
    const { page } = await atPayment();

    const first = page.pay();
    const second = page.pay();
    await settle();

    http.expectOne(checkoutUrl).flush(answer('Booked', 'Confirmed'));
    await Promise.all([first, second]);
    bookedNames();
  });

  it('keeps the flights on screen and names the travellers once booked, though the answer leaves them out', async () => {
    const segment = {
      marketingCarrier: 'ZZ',
      marketingCarrierName: null,
      flightNumber: 'ZZ202',
      origin: 'LHR',
      destination: 'JFK',
      departureLocal: '2026-10-19T07:05:00',
      arrivalLocal: '2026-10-19T09:20:00',
      originTimeZone: 'Europe/London',
      destinationTimeZone: 'America/New_York',
    };
    const toPay = order('AwaitingPayment');
    const flight = { legs: [{ segments: [segment] }], cabin: 'Economy', adults: 1 };
    const { page, fixture } = await atPayment(entry, undefined, {
      ...toPay,
      items: [{ ...toPay.items[0], flight }],
    });

    const paying = page.pay();
    await settle();
    http.expectOne(checkoutUrl).flush(answer('Booked', 'Confirmed'));
    await paying;
    bookedNames();
    await settle();
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent;
    expect(text).toContain('LHR → JFK · ZZ202');
    expect(text).toContain('Ada Testperson');
  });

  it('keeps the key after a challenge, a network error or a payment still in progress', async () => {
    const { page, fixture } = await atPayment();

    const challenged = page.pay();
    await settle();
    const first = http.expectOne(checkoutUrl);
    const key = first.request.headers.get('Idempotency-Key');
    first.flush(answer('ActionRequired'));
    await challenged;
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('contact support');

    const lost = page.pay();
    await settle();
    const second = http.expectOne(checkoutUrl);
    expect(second.request.headers.get('Idempotency-Key')).toBe(key);
    second.error(new ProgressEvent('error')); // the outcome is unknown
    await lost;

    const busy = page.pay();
    await settle();
    const third = http.expectOne(checkoutUrl);
    expect(third.request.headers.get('Idempotency-Key')).toBe(key);
    third.flush(
      { type: 'payment-in-progress', title: 'In progress' },
      { status: 409, statusText: 'Conflict' },
    );
    await busy;
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('still being processed');
  });

  it('withdraws Pay when the server cannot take payment for this exact amount', async () => {
    const { page, fixture } = await atPayment();

    const paying = page.pay();
    await settle();
    http.expectOne(checkoutUrl).flush(
      {
        type: 'payment-not-available',
        title: 'We cannot take payment in this currency yet. You have not been charged.',
      },
      { status: 422, statusText: 'Unprocessable' },
    );
    await paying;
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('You have not been charged.');
    expect(element.textContent).toContain('Payment in XTS is not available yet');
    expect(element.querySelector<HTMLButtonElement>('button[type="submit"]')!.disabled).toBe(true);
    await page.pay();
    await settle();
    http.expectNone(checkoutUrl);
  });

  it('shows a changed price, pays it only once accepted, and with a new key', async () => {
    const { page, fixture } = await atPayment();

    const paying = page.pay();
    await settle();
    const first = http.expectOne(checkoutUrl);
    first.flush(
      { type: 'price-changed', title: 'The price changed.' },
      { status: 422, statusText: 'Unprocessable' },
    );
    await settle();
    http.expectOne('/api/v1/flights/selected-offers/s1/revalidations').flush(
      {
        type: 'price-changed',
        title: 'The price changed',
        status: 422,
        priceQuoteId: 'q1',
        previousTotalPrice: { amount: '122.00', currency: 'XTS' },
        newTotalPrice: { amount: '130.00', currency: 'XTS' },
      },
      { status: 422, statusText: 'Unprocessable' },
    );
    await paying;
    fixture.detectChanges();
    const text = () => (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text()).toContain('130.00');
    expect(text()).not.toContain('Pay XTS');

    await page.pay(); // nothing is sent before the new price is accepted
    http.expectNone(checkoutUrl);

    const accepting = page.acceptPrice();
    await settle();
    const accept = http.expectOne('/api/v1/flights/selected-offers/s1/price-acceptances');
    expect(accept.request.body).toEqual({ priceQuoteId: 'q1' });
    accept.flush({
      selectedOfferId: 's1',
      offerExpiresAt: '2026-10-04T09:00:00+00:00',
      revalidatedAt: '2026-10-04T08:10:00+00:00',
      selectedTotalPrice: { amount: '122.00', currency: 'XTS' },
      totalPrice: { amount: '130.00', currency: 'XTS' },
    });
    await accepting;
    fixture.detectChanges();
    expect(text()).toMatch(/Pay\s+XTS\s*130\.00/);

    const again = page.pay();
    await settle();
    const second = http.expectOne(checkoutUrl);
    expect(second.request.headers.get('Idempotency-Key')).not.toBe(
      first.request.headers.get('Idempotency-Key'),
    );
    second.flush(answer('Booked', 'Confirmed'));
    await again;
    bookedNames();
  });

  /** The order with a promo code: the server's discount and total (ADR 0054). */
  const discounted = (discount: string, total: string) => {
    const base = order('AwaitingPayment');
    return {
      ...base,
      promoCode: 'SUMMER10',
      items: [
        {
          ...base.items[0],
          agreedPrice: { amount: total, currency: 'XTS' },
          priceBreakdown: {
            ...base.items[0].priceBreakdown,
            discount: { amount: discount, currency: 'XTS' },
            total: { amount: total, currency: 'XTS' },
          },
        },
      ],
    };
  };

  async function withPromo() {
    const at = await atPayment();
    const element = at.fixture.nativeElement as HTMLElement;
    const text = () => element.textContent?.replace(/\s+/g, ' ') ?? '';
    const field = element.querySelector('app-promo-code input') as HTMLInputElement;
    field.value = 'SUMMER10';
    field.dispatchEvent(new Event('input'));
    (element.querySelector('app-promo-code button') as HTMLButtonElement).click();
    await settle();
    at.fixture.detectChanges();
    await at.page.pay(); // held back while the total is being worked out
    http.expectNone(checkoutUrl);
    http.expectOne(`/api/v1/orders/${orderId}/promo-code`).flush(discounted('12.20', '109.80'));
    await settle();
    at.fixture.detectChanges();
    return { ...at, text };
  }

  it('applies a promo code and shows the server’s discount and total, on the Pay button too', async () => {
    const { text } = await withPromo();

    expect(text()).toMatch(/Discount \(SUMMER10\)\s*−XTS\s*12\.20/);
    expect(text()).toMatch(/Total\s*XTS\s*109\.80/);
    expect(text()).toMatch(/Pay XTS\s*109\.80/);
    expect(text()).toMatch(/Promo code applied\. Your total is now XTS\s*109\.80/);
  });

  it('F-149: shows the new total when the discount changed at payment, and pays it with a new key', async () => {
    const { page, fixture, text } = await withPromo();

    const paying = page.pay();
    await settle();
    const first = http.expectOne(checkoutUrl);
    first.flush({ type: 'promo-discount-changed' }, { status: 422, statusText: 'x' });
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}`).flush(discounted('13.00', '117.00'));
    await paying;
    fixture.detectChanges();
    expect(text()).toMatch(/Your total is now XTS\s*117\.00\. Your card has not been charged\./);
    expect(text()).toMatch(/Pay XTS\s*117\.00/);

    const again = page.pay();
    await settle();
    const second = http.expectOne(checkoutUrl);
    expect(second.request.headers.get('Idempotency-Key')).not.toBe(
      first.request.headers.get('Idempotency-Key'),
    );
    second.flush(answer('Booked', 'Confirmed'));
    await again;
    bookedNames();
  });

  it('F-149: says when the code no longer applies, with the full total', async () => {
    const { page, fixture, text } = await withPromo();

    const paying = page.pay();
    await settle();
    http
      .expectOne(checkoutUrl)
      .flush({ type: 'promo-discount-changed' }, { status: 422, statusText: 'x' });
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}`).flush(order('AwaitingPayment'));
    await paying;
    fixture.detectChanges();
    expect(text()).toContain('Promo code SUMMER10 no longer applies to this booking.');
    expect(text()).toMatch(/Pay XTS\s*122\.00/);
  });

  it('F-149: with a code, never shows an accepted new price as the total to pay', async () => {
    const { page, fixture, text } = await withPromo();

    const paying = page.pay();
    await settle();
    http.expectOne(checkoutUrl).flush({ type: 'price-changed' }, { status: 422, statusText: 'x' });
    await settle();
    http.expectOne('/api/v1/flights/selected-offers/s1/revalidations').flush({
      selectedOfferId: 's1',
      totalPrice: { amount: '130.00', currency: 'XTS' },
      serviceFee: { amount: '5.00', currency: 'XTS' },
    });
    await paying;
    fixture.detectChanges();
    expect(text()).toMatch(/XTS\s*130\.00 before your promo code/);
    expect(text()).not.toContain('Pay XTS');
    expect(text()).toContain('If your total changes, we show it before anything is charged.');

    const next = page.pay();
    await settle();
    http
      .expectOne(checkoutUrl)
      .flush({ type: 'promo-discount-changed' }, { status: 422, statusText: 'x' });
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}`).flush(discounted('13.00', '117.00'));
    await next;
    fixture.detectChanges();
    expect(text()).toMatch(/Pay XTS\s*117\.00/);
  });

  it('locks the promo code while a payment is unresolved, and unlocks it after a decline', async () => {
    const { page, fixture, text } = await withPromo();

    const challenged = page.pay();
    await settle();
    http
      .expectOne(checkoutUrl)
      .flush({ ...answer('ActionRequired'), order: discounted('12.20', '109.80') });
    await challenged;
    fixture.detectChanges();
    expect(text()).toContain('Payment has started, so the promo code cannot be changed.');

    const declined = page.pay();
    await settle();
    http
      .expectOne(checkoutUrl)
      .flush({ ...answer('Declined'), order: discounted('12.20', '109.80') });
    await declined;
    fixture.detectChanges();
    expect(text()).toContain('Promo code SUMMER10 applied');
  });

  it('shows the server price breakdown at payment, with the service fee line', async () => {
    const { fixture } = await atPayment();
    const breakdown = (fixture.nativeElement as HTMLElement).querySelector('app-price-breakdown');
    const text = breakdown?.textContent?.replace(/\s+/g, ' ') ?? '';
    expect(text).toMatch(/Fare\s*XTS\s*117\.00/);
    expect(text).toMatch(/Service fee\s*XTS\s*5\.00/);
    expect(text).toMatch(/Total\s*XTS\s*122\.00/);
  });

  it('F-05: shows a service fee change with the same supplier price, and pays only once accepted', async () => {
    const { page, fixture } = await atPayment();

    const paying = page.pay();
    await settle();
    http
      .expectOne(checkoutUrl)
      .flush(
        { type: 'price-changed', title: 'The price changed.' },
        { status: 422, statusText: 'Unprocessable' },
      );
    await settle();
    http.expectOne('/api/v1/flights/selected-offers/s1/revalidations').flush(
      {
        type: 'price-changed',
        title: 'The price changed',
        status: 422,
        priceQuoteId: 'q2',
        previousTotalPrice: { amount: '122.00', currency: 'XTS' },
        newTotalPrice: { amount: '124.00', currency: 'XTS' },
        previousServiceFee: { amount: '5.00', currency: 'XTS' },
        newServiceFee: { amount: '7.00', currency: 'XTS' },
      },
      { status: 422, statusText: 'Unprocessable' },
    );
    await paying;
    fixture.detectChanges();
    const text = () =>
      ((fixture.nativeElement as HTMLElement).textContent ?? '').replace(/\s+/g, ' ');
    expect(text()).toMatch(/changed to XTS\s*124\.00 \(was XTS\s*122\.00\)/);
    expect(text()).toMatch(/Service fee: XTS\s*7\.00 \(was XTS\s*5\.00\)/);
    expect(text()).not.toContain('Pay XTS');

    await page.pay();
    http.expectNone(checkoutUrl);

    const accepting = page.acceptPrice();
    await settle();
    http.expectOne('/api/v1/flights/selected-offers/s1/price-acceptances').flush({
      selectedOfferId: 's1',
      offerExpiresAt: '2026-10-04T09:00:00+00:00',
      revalidatedAt: '2026-10-04T08:10:00+00:00',
      selectedTotalPrice: { amount: '117.00', currency: 'XTS' },
      totalPrice: { amount: '124.00', currency: 'XTS' },
      serviceFee: { amount: '7.00', currency: 'XTS' },
    });
    await accepting;
    fixture.detectChanges();
    expect(text()).toMatch(/Service fee\s*XTS\s*7\.00/);
    expect(text()).toMatch(/Pay\s+XTS\s*124\.00/);
  });

  it('resumes a payment after a reload with the same key and method, never a second payment', async () => {
    sessionStorage.setItem(
      `booking:${orderId}:payment`,
      JSON.stringify({ key: 'kept-key', token: 'pm_mock_timeout_authorized' }),
    );
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ orderId }) } },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(BookingPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}`).flush(order('AwaitingPayment'));
    await settle();
    noAccount();
    http.expectOne('/api/v1/payments/entry').flush(entry);
    await settle();

    const resumed = http.expectOne(checkoutUrl);
    expect(resumed.request.headers.get('Idempotency-Key')).toBe('kept-key');
    expect(resumed.request.body).toEqual({ paymentMethodToken: 'pm_mock_timeout_authorized' });
    resumed.flush(answer('Booked', 'Confirmed'));
    await settle();
    bookedNames();
    expect(sessionStorage.getItem(`booking:${orderId}:payment`)).toBeNull(); // final: forgotten
  });

  it('uses a new key after a decline, so another method is a new payment', async () => {
    const { page, fixture } = await atPayment();

    page.paymentMethod.setValue('pm_mock_declined');
    const declined = page.pay();
    await settle();
    const first = http.expectOne(`/api/v1/orders/${orderId}/checkout`);
    first.flush({
      orderId,
      outcome: 'Declined',
      payment: 'Declined',
      customerAction: null,
      order: order('AwaitingPayment'),
    });
    await declined;
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('nothing was charged');

    page.paymentMethod.setValue('pm_mock_approved');
    const retried = page.pay();
    await settle();
    const second = http.expectOne(`/api/v1/orders/${orderId}/checkout`);
    expect(second.request.headers.get('Idempotency-Key')).not.toBe(
      first.request.headers.get('Idempotency-Key'),
    );
    second.flush({
      orderId,
      outcome: 'Booked',
      payment: 'Accepted',
      customerAction: null,
      order: order('Confirmed'),
    });
    await retried;
    bookedNames();
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('MOCK42');
  });

  describe('with card entry (Stripe Payment Element, ADR 0006)', () => {
    const cardEntry = {
      mode: 'Card',
      testMethods: [],
      publishableKey: 'pk_test_fixture',
      currencies: [{ code: 'XTS', minorUnitDigits: 2 }],
    };
    const checkoutUrl = `/api/v1/orders/${orderId}/checkout`;
    const answer = (
      outcome: string,
      customerAction: string | null = null,
      status = 'AwaitingPayment',
    ) => ({
      orderId,
      outcome,
      payment: outcome,
      customerAction,
      order: order(status),
    });

    function fakeStripe(options: { submitError?: string } = {}) {
      const calls = {
        elements: [] as object[],
        updates: [] as object[],
        mounted: 0,
        tokens: 0,
        challenged: [] as string[],
      };
      const elements = {
        create: () => ({ mount: () => void calls.mounted++, destroy: () => undefined }),
        submit: () =>
          Promise.resolve(options.submitError ? { error: { message: options.submitError } } : {}),
        update: (opts: object) => void calls.updates.push(opts),
      };
      const stripe: StripeJs = {
        elements: (opts) => {
          calls.elements.push(opts);
          return elements;
        },
        createConfirmationToken: () => {
          calls.tokens++;
          return Promise.resolve({ confirmationToken: { id: `ctoken_${calls.tokens}` } });
        },
        handleNextAction: ({ clientSecret }) => {
          calls.challenged.push(clientSecret);
          return Promise.resolve({});
        },
      };
      return { stripe, calls };
    }

    async function payAnswering(page: { pay(): Promise<void> }, ...answers: object[]) {
      const paying = page.pay();
      const sent = [];
      for (const body of answers) {
        await settle();
        const request = http.expectOne(checkoutUrl);
        sent.push(request.request);
        request.flush(body);
      }
      await paying;
      if ((answers.at(-1) as { outcome?: string }).outcome === 'Booked') {
        bookedNames();
      }
      return sent;
    }

    it('mounts a cards-only component for the server price and pays with the ConfirmationToken Stripe created', async () => {
      const { stripe, calls } = fakeStripe();
      const { page } = await atPayment(cardEntry, stripe);

      expect(calls.mounted).toBe(1);
      expect(calls.elements[0]).toEqual({
        mode: 'payment',
        amount: 12200,
        currency: 'xts',
        captureMethod: 'manual',
        paymentMethodTypes: ['card'],
      });

      const [sent] = await payAnswering(page, answer('Booked', null, 'Confirmed'));

      expect(sent.body).toEqual({ paymentMethodToken: 'ctoken_1' }); // an id, never card data
      expect(sent.headers.get('Idempotency-Key')).toMatch(/^[0-9a-f-]{36}$/);
      expect(calls.tokens).toBe(1);
    });

    it('completes a 3-D Secure check with Stripe and repeats the same request once', async () => {
      const { stripe, calls } = fakeStripe();
      const { page } = await atPayment(cardEntry, stripe);

      const [first, again] = await payAnswering(
        page,
        answer('ActionRequired', 'pi_secret_1'),
        answer('Booked', null, 'Confirmed'),
      );

      expect(calls.challenged).toEqual(['pi_secret_1']);
      expect(again.headers.get('Idempotency-Key')).toBe(first.headers.get('Idempotency-Key')); // the same attempt
      expect(again.body).toEqual({ paymentMethodToken: 'ctoken_1' });
      expect(calls.tokens).toBe(1); // one token, one attempt
    });

    it('lets the server decide after a check: declined ends the attempt, and the next Pay is a new token and key', async () => {
      const { stripe, calls } = fakeStripe();
      const { page, fixture } = await atPayment(cardEntry, stripe);

      const [first] = await payAnswering(
        page,
        answer('ActionRequired', 'pi_secret_2'),
        answer('Declined'),
      );
      fixture.detectChanges();
      expect((fixture.nativeElement as HTMLElement).textContent).toContain('nothing was charged');

      const [next] = await payAnswering(page, answer('Booked', null, 'Confirmed'));
      expect(next.headers.get('Idempotency-Key')).not.toBe(first.headers.get('Idempotency-Key'));
      expect(next.body).toEqual({ paymentMethodToken: 'ctoken_2' });
    });

    it('never offers the check twice, also while the payment is still pending', async () => {
      const { stripe, calls } = fakeStripe();
      const { page, fixture } = await atPayment(cardEntry, stripe);

      const paying = page.pay();
      await settle();
      http.expectOne(checkoutUrl).flush(answer('ActionRequired', 'pi_secret_3'));
      await settle();
      http.expectOne(checkoutUrl).flush(answer('PaymentPending'));
      await vi.advanceTimersByTimeAsync(3000);
      http.expectOne(checkoutUrl).flush(answer('ActionRequired', 'pi_secret_3'));
      await paying;
      fixture.detectChanges();

      expect(calls.challenged).toEqual(['pi_secret_3']); // once
      expect((fixture.nativeElement as HTMLElement).textContent).toContain('contact support');
    });

    it('repeats an attempt whose answer was lost with the same token and key, never a second card payment', async () => {
      const { stripe, calls } = fakeStripe();
      const { page } = await atPayment(cardEntry, stripe);

      const lost = page.pay();
      await settle();
      const first = http.expectOne(checkoutUrl);
      first.error(new ProgressEvent('error'));
      await lost;
      const [again] = await payAnswering(page, answer('Booked', null, 'Confirmed'));

      expect(again.headers.get('Idempotency-Key')).toBe(
        first.request.headers.get('Idempotency-Key'),
      );
      expect(again.body).toEqual({ paymentMethodToken: 'ctoken_1' });
      expect(calls.tokens).toBe(1);
    });

    it('shows the accepted new price in the card component (display only: the server charges its own)', async () => {
      const { stripe, calls } = fakeStripe();
      const { page } = await atPayment(cardEntry, stripe);

      const paying = page.pay();
      await settle();
      http
        .expectOne(checkoutUrl)
        .flush(
          { type: 'price-changed', title: 'The price changed.' },
          { status: 422, statusText: 'Unprocessable' },
        );
      await settle();
      http.expectOne('/api/v1/flights/selected-offers/s1/revalidations').flush(
        {
          type: 'price-changed',
          title: 'The price changed',
          status: 422,
          priceQuoteId: 'q9',
          newTotalPrice: { amount: '130.00', currency: 'XTS' },
        },
        { status: 422, statusText: 'Unprocessable' },
      );
      await paying;
      const accepting = (page as unknown as { acceptPrice(): Promise<void> }).acceptPrice();
      await settle();
      http.expectOne('/api/v1/flights/selected-offers/s1/price-acceptances').flush({
        selectedOfferId: 's1',
        offerExpiresAt: '2026-10-04T09:00:00+00:00',
        revalidatedAt: '2026-10-04T08:10:00+00:00',
        selectedTotalPrice: { amount: '122.00', currency: 'XTS' },
        totalPrice: { amount: '130.00', currency: 'XTS' },
      });
      await accepting;

      expect(calls.updates).toEqual([{ amount: 13000, currency: 'xts' }]);
    });

    it('sends nothing when the card is invalid', async () => {
      const { stripe } = fakeStripe({ submitError: 'Your card number is incomplete.' });
      const { page, fixture } = await atPayment(cardEntry, stripe);

      await page.pay();
      fixture.detectChanges();

      http.expectNone(checkoutUrl);
      expect((fixture.nativeElement as HTMLElement).textContent).toContain(
        'Your card number is incomplete.',
      );
    });
  });

  // ADR 0030 §7: a confirmed hotel stay shows the agreed terms its refund follows, in hotel wording.
  it.each([
    [
      {
        refundable: true,
        freeCancellationUntil: '2099-11-08T12:00:00+00:00',
        penaltyAfterDeadline: { amount: '120', currency: 'XTS' },
      },
      /Free cancellation if you ask before .*2099.*; after that, .*120.* is kept./,
    ],
    [
      { refundable: false, freeCancellationUntil: null, penaltyAfterDeadline: null },
      /This rate is non-refundable/,
    ],
  ])('shows a hotel stay its agreed cancellation terms (%#)', async (cancellation, expected) => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ orderId }) } },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(BookingPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    const confirmed = order('Confirmed');
    http.expectOne(`/api/v1/orders/${orderId}`).flush({
      ...confirmed,
      items: [
        {
          ...confirmed.items[0],
          product: 'Hotel',
          bookingReference: 'MH1234',
          cancellation,
          hotel: {
            hotel: 'Mock Central Hotel',
            address: '1 Mock Street',
            checkIn: '2026-11-10',
            checkOut: '2026-11-13',
            nights: 3,
            room: 'Double room',
            board: 'Breakfast',
          },
        },
      ],
      cancellationRequest: null,
    });
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}/travellers`).flush({
      contact: {},
      travellers: [{ position: 0, givenNames: 'Grace', surname: 'Testperson', type: 'Adult' }],
    });
    await settle();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('.cancellation-terms')?.textContent).toMatch(expected);
    expect(element.textContent).toContain('Our team cancels with the hotel');
    expect(element.textContent).toContain('Back to hotels');
    // BUG-002: what was booked, and for whom.
    const summary = element.querySelector('.summary')!.textContent!.replace(/\s+/g, ' ');
    expect(summary).toContain('Mock Central Hotel, 1 Mock Street');
    expect(summary).toContain('(3 nights) · Double room, Breakfast included'); // worded as on hotel search
    expect(summary).toMatch(/Guests\s*Grace Testperson/);
  });

  // A hotel booking opened again once signed out leads back to the hotel search, as before signing out.
  it('keeps the way back to hotel search for a hotel booking once signed out', async () => {
    sessionStorage.setItem(`booking:${orderId}:product`, 'Hotel'); // this browser showed the order before
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ orderId }) } },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(BookingPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
    fixture.detectChanges();

    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Sign in to see and complete your booking.');
    expect(element.textContent).toContain('Back to hotels');
    expect(element.textContent).not.toContain('Back to flights');
  });

  // QA BUG-005: a date of birth that does not fit the traveller's type is flagged on that traveller, with the reason,
  // before anything is sent (the server still checks).
  it('flags a date of birth that does not fit the traveller type, on that traveller, and sends nothing', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ orderId }) } },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(BookingPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    const awaiting = order('AwaitingPayment');
    http.expectOne(`/api/v1/orders/${orderId}`).flush({
      ...awaiting,
      items: [
        {
          ...awaiting.items[0],
          travellers: {
            adults: 1,
            children: 1,
            infants: 0,
            documentsRequired: false,
            ageOn: '2026-10-26',
          },
        },
      ],
    });
    await settle();
    noAccount();
    await settle();
    fixture.detectChanges();
    const page = fixture.componentInstance as unknown as {
      travellers: { at(i: number): { patchValue(v: object): void } };
      contact: { setValue(v: object): void };
      saveTravellers(): Promise<void>;
    };
    page.travellers.at(0).patchValue({
      givenNames: 'Ada',
      surname: 'Testperson',
      dateOfBirth: '1990-05-17',
      gender: 'Female',
      ...passport,
    });
    page.travellers.at(1).patchValue({
      givenNames: 'Allegra',
      surname: 'Testperson',
      dateOfBirth: '1995-03-03',
      gender: 'Female',
      ...passport,
    });
    page.contact.setValue({ email: 'ada@example.com', phone: '+447700900123' });

    await page.saveTravellers();
    await settle();
    fixture.detectChanges();

    http.expectNone(`/api/v1/orders/${orderId}/travellers`);
    const element = fixture.nativeElement as HTMLElement;
    const fieldsets = element.querySelectorAll('fieldset.traveller');
    expect(fieldsets[0].querySelector('.field-error')).toBeNull();
    expect(fieldsets[1].querySelector('.field-error')?.textContent).toContain(
      'This traveller must be 2 to 11 years old on',
    );
    expect(fieldsets[1].querySelector('app-date-field input')?.getAttribute('aria-invalid')).toBe(
      'true',
    );
  });

  // Ages are counted as the server counts them (DateOnly.AddYears): a 29 February birthday is reached on 28 February in
  // a year without one, and on 29 February in a leap year.
  it('counts a 29 February birthday as the server does', () => {
    const fits = (type: 'Adult' | 'Child' | 'Infant', birth: string, ageOn: string) =>
      ageForType(type, ageOn)(new FormControl(birth, { nonNullable: true })) === null;

    expect(fits('Infant', '2024-02-29', '2026-02-27')).toBe(true); // still 1
    expect(fits('Child', '2024-02-29', '2026-02-27')).toBe(false);
    expect(fits('Infant', '2024-02-29', '2026-02-28')).toBe(false); // 2 on 28 February: no 29th in 2026
    expect(fits('Child', '2024-02-29', '2026-02-28')).toBe(true);
    expect(fits('Child', '2016-02-29', '2028-02-28')).toBe(true); // still 11: 2028 has a 29th
    expect(fits('Adult', '2016-02-29', '2028-02-28')).toBe(false);
    expect(fits('Adult', '2016-02-29', '2028-02-29')).toBe(true); // 12 on the day
    expect(fits('Infant', '2026-02-28', '2026-02-28')).toBe(true); // born on the travel date
    expect(fits('Infant', '2026-03-01', '2026-02-28')).toBe(false); // born after it
  });

  // The server counts ages on the order's last travel date (the latest of its items'), not the first item's.
  it("checks ages on the order's latest travel date when it has several items", async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ orderId }) } },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(BookingPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    const awaiting = order('AwaitingPayment');
    const travellers = (ageOn: string) => ({
      adults: 1,
      children: 1,
      infants: 0,
      documentsRequired: false,
      ageOn,
    });
    http.expectOne(`/api/v1/orders/${orderId}`).flush({
      ...awaiting,
      items: [
        { ...awaiting.items[0], travellers: travellers('2026-10-26') },
        { ...awaiting.items[0], itemId: 'i2', travellers: travellers('2026-11-05') },
      ],
    });
    await settle();
    noAccount();
    await settle();
    fixture.detectChanges();
    const child = (
      fixture.componentInstance as unknown as {
        travellers: { at(i: number): { controls: { dateOfBirth: FormControl<string> } } };
      }
    ).travellers.at(1).controls.dateOfBirth;

    child.setValue('2024-11-01'); // 1 on 26 October, 2 on 5 November: a child on the order's last travel date
    expect(child.hasError('ageForType')).toBe(false);

    child.setValue('2025-01-01'); // still 1 on 5 November
    child.markAsTouched();
    fixture.detectChanges();
    expect(child.hasError('ageForType')).toBe(true);
    const hint = (fixture.nativeElement as HTMLElement)
      .querySelectorAll('fieldset.traveller')[1]
      .querySelector('.field-error')?.textContent;
    expect(hint).toContain('5 November 2026'); // British English, whatever the browser language
  });

  // BUG-003: signing out (from the header) takes the booking and the travellers' names off the screen at once.
  it('drops the booking from the screen when the customer signs out', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ orderId }) } },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(BookingPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    http
      .expectOne(`/api/v1/orders/${orderId}`)
      .flush({ ...order('Confirmed'), cancellationRequest: null });
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}/travellers`).flush({
      contact: {},
      travellers: [{ position: 0, givenNames: 'Ada', surname: 'Testperson', type: 'Adult' }],
    });
    await settle();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).toContain('MOCK42');
    expect(element.textContent).toContain('Ada Testperson');

    const signedOut = TestBed.inject(CustomerSession).signOut();
    http
      .expectOne('/api/v1/session/sign-out')
      .flush(null, { status: 204, statusText: 'No Content' });
    // ADR 0052: then whether to continue at the tenant (not without one: the page stays).
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne('/api/v1/session/sign-in-options').flush({ available: false });
    await signedOut;
    await settle();
    fixture.detectChanges();

    expect(element.textContent).not.toContain('MOCK42');
    expect(element.textContent).not.toContain('Ada Testperson');
    expect(element.querySelector('.summary')).toBeNull();
    expect(element.textContent).toContain('Sign in to see and complete your booking.');
  });

  // BUG-002: a confirmed flight shows its flights (local times, as booked) and the travellers, in order.
  it('shows a confirmed flight booking its flights and travellers', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ orderId }) } },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(BookingPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    const confirmed = order('Confirmed');
    const segment = (no: string, from: string, to: string, dep: string, arr: string) => ({
      marketingCarrier: 'ZZ',
      marketingCarrierName: no === 'ZZ202' ? 'Zulu Air' : null, // ZZ203: an airline outside our data (F-135)
      flightNumber: no,
      origin: from,
      destination: to,
      departureLocal: dep,
      arrivalLocal: arr,
      originTimeZone: from === 'LHR' ? 'Europe/London' : 'America/New_York',
      destinationTimeZone: to === 'LHR' ? 'Europe/London' : 'America/New_York',
    });
    http.expectOne(`/api/v1/orders/${orderId}`).flush({
      ...confirmed,
      items: [
        {
          ...confirmed.items[0],
          product: 'Flight',
          flight: {
            legs: [
              {
                segments: [
                  segment('ZZ202', 'LHR', 'JFK', '2026-10-19T07:05:00', '2026-10-19T09:20:00'),
                ],
              },
              {
                segments: [
                  segment('ZZ203', 'JFK', 'LHR', '2026-10-26T18:00:00', '2026-10-27T06:10:00'),
                ],
              },
            ],
            cabin: 'Economy',
            adults: 2,
            children: 0,
            infants: 0,
          },
        },
      ],
      cancellationRequest: null,
    });
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}/travellers`).flush({
      contact: {},
      travellers: [
        { position: 1, givenNames: 'George', surname: 'Testperson', type: 'Adult' },
        { position: 0, givenNames: 'Ada', surname: 'Testperson', type: 'Adult' },
      ],
    });
    await settle();
    fixture.detectChanges();

    const summary = (fixture.nativeElement as HTMLElement)
      .querySelector('.summary')!
      .textContent!.replace(/\s+/g, ' ');
    expect(summary).toContain('Flights (each airport’s local time)');
    expect(summary).toMatch(/LHR → JFK · Zulu Air ZZ202 · .*, 07:05 – 09:20/);
    expect(summary).toMatch(/JFK → LHR · ZZ203 · .*, 18:00 – 06:10/);
    expect(summary).toMatch(/Travellers\s*Ada Testperson, George Testperson/);
    // CUS-15: what happens next, for a confirmed flight.
    const next = (fixture.nativeElement as HTMLElement).querySelector('.next-steps')!;
    expect(next.querySelector('h2')!.textContent?.trim()).toBe('What happens next');
    expect(next.textContent).toContain('Check in with the airline');
    expect(next.querySelector('a')!.getAttribute('href')).toBe('/help');
  });

  // CUS-16, CUS-18, CUS-19: a confirmed booking's tickets, refunds and the indicative cancellation quote.
  async function confirmedPage(changes: object) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ orderId }) } },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(BookingPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}`).flush({
      ...order('Confirmed'),
      cancellationRequest: null,
      ...changes,
    });
    await settle();
    http
      .match(`/api/v1/orders/${orderId}/travellers`)
      .forEach((r) => r.flush({ contact: {}, travellers: [] }));
    await settle();
    fixture.detectChanges();
    const page = fixture.componentInstance as unknown as {
      seeQuote(): Promise<void>;
      requestCancellation(): Promise<void>;
    };
    return { fixture, page, element: fixture.nativeElement as HTMLElement };
  }

  it('shows a ticketed flight its e-ticket numbers and the way to its printable itinerary', async () => {
    const confirmed = order('Confirmed');
    const { element } = await confirmedPage({
      items: [
        {
          ...confirmed.items[0],
          product: 'Flight',
          ticketNumbers: ['0001234567890', '0001234567891'],
        },
      ],
    });

    expect(element.querySelector('.summary')!.textContent).toContain('E-ticket numbers');
    expect([...element.querySelectorAll('.ticket')].map((t) => t.textContent?.trim())).toEqual([
      '0001234567890',
      '0001234567891',
    ]);
    expect(element.querySelector('.itinerary-link')?.getAttribute('href')).toBe(
      `/booking/${orderId}/itinerary`,
    );
  });

  it('shows no ticket block before tickets are issued', async () => {
    const { element } = await confirmedPage({});

    expect(element.textContent).not.toContain('E-ticket numbers');
  });

  it('F-68: shows each refund in its customer status, the amount only when the server sends one', async () => {
    const refund = (
      refundId: string,
      status: string,
      amount: string | null,
      refundedAt: string | null,
    ) => ({
      refundId,
      status,
      amount: amount ? { amount, currency: 'XTS' } : null,
      openedAt: '2026-10-05T08:00:00+00:00',
      refundedAt,
      itemIds: ['i1'],
    });
    const { element } = await confirmedPage({
      status: 'Cancelled',
      refunds: [
        refund('r1', 'Processing', null, null),
        refund('r2', 'Refunded', '100.00', '2026-10-07T08:00:00+00:00'),
        refund('r3', 'Delayed', '50.00', null),
        refund('r4', 'NoRefund', '0.0000', null),
      ],
    });

    const rows = [...element.querySelectorAll('.refund')].map((r) =>
      r.textContent!.replace(/\s+/g, ' ').trim(),
    );
    expect(rows).toHaveLength(4);
    expect(rows[0]).toContain('We are processing your refund');
    expect(rows[0]).not.toContain('XTS');
    expect(rows[1]).toMatch(/Refunded on 7 October 2026.*100\.00/);
    expect(rows[2]).toMatch(/Your refund is delayed; our team will contact you.*50\.00/);
    expect(rows[3]).toContain('Nothing to refund');
    expect(rows[3]).not.toContain('XTS');
  });

  it('shows the server quote line by line with its total before asking to cancel', async () => {
    const { page, fixture, element } = await confirmedPage({});

    const quoting = page.seeQuote();
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}/cancellation-quote`).flush({
      orderId,
      quotedAt: '2026-10-05T08:00:00+00:00',
      items: [
        {
          itemId: 'i1',
          product: 'Flight',
          basis: 'SupplierQuote',
          paid: { amount: '122.00', currency: 'XTS' },
          refund: { amount: '80.00', currency: 'XTS' },
          fee: { amount: '10.00', currency: 'XTS' },
          atLeast: false,
        },
      ],
      totalRefund: { amount: '80.00', currency: 'XTS' },
    });
    await quoting;
    fixture.detectChanges();

    const quote = element.querySelector('.quote')!.textContent!.replace(/\s+/g, ' ');
    expect(quote).toMatch(/Flight.*80\.00 back.*after our cancellation fee of .*10\.00/);
    expect(quote).toMatch(/Estimated refund.*80\.00/);
    expect(quote).toContain('This is an estimate as of');
    expect(quote).toContain('Our team confirms the refund when the booking is cancelled.');
  });

  it('says when the quote is unavailable, and still lets the customer ask to cancel', async () => {
    const { page, fixture, element } = await confirmedPage({});

    const quoting = page.seeQuote();
    await settle();
    http
      .expectOne(`/api/v1/orders/${orderId}/cancellation-quote`)
      .flush({ type: 'try-again' }, { status: 503, statusText: 'Service Unavailable' });
    await quoting;
    fixture.detectChanges();

    expect(element.textContent).toContain(
      'We cannot estimate it right now; you can still ask to cancel.',
    );
    const ask = [...element.querySelectorAll('button')].find((b) =>
      b.textContent?.includes('Ask to cancel this booking'),
    )!;
    expect(ask.disabled).toBe(false);

    const asking = page.requestCancellation();
    await settle();
    http
      .expectOne(`/api/v1/orders/${orderId}/cancellation-requests`)
      .flush({}, { status: 202, statusText: 'Accepted' });
    await settle();
    http
      .expectOne(`/api/v1/orders/${orderId}`)
      .flush({ ...order('Confirmed'), cancellationRequest: null });
    await asking;
  });

  it('turns an amount into minor units by text, never by floating point', () => {
    expect([
      minorUnits('122.00', 2),
      minorUnits('0.1', 2),
      minorUnits('19.99', 2),
      minorUnits('5', 2),
      minorUnits('123.4500', 2),
      minorUnits('1.230', 3),
      minorUnits('0.001', 3),
      minorUnits('1500', 0),
      minorUnits('1500.0000', 0),
    ]).toEqual([12200, 10, 1999, 500, 12345, 1230, 1, 1500, 1500]);
  });

  it('refuses digits beyond the currency exponent, never rounding them', () => {
    expect(() => minorUnits('1.005', 2)).toThrow();
    expect(() => minorUnits('1.0005', 3)).toThrow();
    expect(() => minorUnits('0.5', 0)).toThrow();
    expect(() => minorUnits('1e3', 2)).toThrow();
  });

  it('offers no payment in a currency the provider cannot charge', async () => {
    const { page, fixture } = await atPayment({
      ...entry,
      currencies: [{ code: 'TND', minorUnitDigits: 3 }],
    });
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('Payment in XTS is not available yet');
    expect(element.querySelector<HTMLButtonElement>('button[type="submit"]')!.disabled).toBe(true);
    await page.pay();
    await settle();
    http.expectNone(`/api/v1/orders/${orderId}/checkout`);
  });
});

// CUS-09, CUS-21, CUS-22: the travellers step's phone and country fields, the names hint, the profile prefill and the
// saved-traveller picker (F-136).
describe('BookingPage travellers step', () => {
  let http: HttpTestingController;
  const profileUrl = '/api/v1/customers/me/profile';
  const savedUrl = '/api/v1/customers/me/travellers';
  const saved = (travellers: object[]) => ({
    consentWording: { version: 'saved-travellers-draft1', text: 'Consent' },
    maxTravellers: 9,
    travellers,
  });
  const ada = {
    travellerId: 't-ada',
    givenNames: 'Ada',
    surname: 'Testperson',
    dateOfBirth: '1990-05-17',
    gender: 'Female',
    consentWordingVersion: 'saved-travellers-draft1',
    consentedAt: '2026-09-01T10:00:00+00:00',
  };
  const bob = {
    ...ada,
    travellerId: 't-bob',
    givenNames: 'Bob',
    dateOfBirth: '1985-01-02',
    gender: 'Male',
  };
  const allegra = {
    ...ada,
    travellerId: 't-allegra',
    givenNames: 'Allegra',
    dateOfBirth: '2018-03-03',
  };

  type Page = {
    travellers: {
      at(i: number): {
        getRawValue(): Record<string, string | null>;
        patchValue(v: object): void;
      };
    };
    contact: {
      controls: {
        email: FormControl<string>;
        phone: FormControl<string | null>;
      };
      setValue(v: object): void;
    };
    saveTravellers(): Promise<void>;
  };

  beforeEach(() => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    document.cookie = 'tb-customer-hint=1; Path=/';
  });

  afterEach(() => {
    // The wallet beside the payment never holds it up (account-lists.spec.ts); none here.
    http.match((r) => r.url === '/api/v1/customers/me/wallet');
    http.verify();
    vi.useRealTimers();
    document.cookie = 'tb-customer-hint=; Path=/; Max-Age=0';
    sessionStorage.clear();
  });

  async function settle() {
    await vi.advanceTimersByTimeAsync(0);
  }

  type Answer = object | number;

  function answer(url: string, body: Answer) {
    const request = http.expectOne(url);
    if (typeof body === 'number') {
      request.flush(null, { status: body, statusText: 'Error' });
    } else {
      request.flush(body);
    }
  }

  /** The travellers step of a payable order, with what the account reads answer (a status code for a failure). */
  async function travellersStep(
    options: {
      profile?: Answer;
      travellers?: Answer;
      adults?: number;
      children?: number;
      documents?: boolean;
      beforeAccount?: (page: Page) => void;
    } = {},
  ) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ orderId }) } },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(BookingPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    const awaiting = order('AwaitingPayment');
    http.expectOne(`/api/v1/orders/${orderId}`).flush({
      ...awaiting,
      items: [
        {
          ...awaiting.items[0],
          product: 'Flight',
          travellers: {
            adults: options.adults ?? 1,
            children: options.children ?? 0,
            infants: 0,
            documentsRequired: options.documents ?? false,
            ageOn: '2026-10-26',
          },
        },
      ],
    });
    await settle();
    const page = fixture.componentInstance as unknown as Page;
    options.beforeAccount?.(page);
    answer(profileUrl, options.profile ?? 500);
    answer(savedUrl, options.travellers ?? saved([]));
    await settle();
    fixture.detectChanges();
    return { fixture, page, element: fixture.nativeElement as HTMLElement };
  }

  function select(element: HTMLElement, selector: string): HTMLSelectElement {
    return element.querySelector<HTMLSelectElement>(selector)!;
  }

  it('preselects +216 and sends the phone as E.164 from the national number', async () => {
    const { fixture, page, element } = await travellersStep();

    expect(element.querySelector('.phone .code .visually-hidden')?.textContent).toBe(
      'Country code: Tunisia',
    );
    expect(element.querySelector('.phone .code .dial')?.textContent).toBe('+216');
    const number = element.querySelector<HTMLInputElement>('#contact-phone')!;
    number.value = '20 123 456';
    number.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    expect(page.contact.controls.phone.value).toBe('+21620123456');
    expect(page.contact.controls.phone.valid).toBe(true);
  });

  it('shows who is being typed, how complete the card is, and the age the server will count', async () => {
    const { fixture, page, element } = await travellersStep();
    const card = element.querySelector('fieldset.traveller')!;
    const go = element.querySelector('button[type="submit"]')!;
    expect(card.querySelector('.who-ring.complete')).toBeNull();
    expect(go.classList).toContain('unready'); // grey, but it can be pressed: it says what is missing

    const type = (name: string, value: string) => {
      const field = element.querySelector<HTMLInputElement>(`input[formcontrolname="${name}"]`)!;
      field.value = value;
      field.dispatchEvent(new Event('input', { bubbles: true }));
    };
    type('givenNames', 'Ada');
    type('surname', 'Testperson');
    fixture.detectChanges();
    expect(card.querySelector('.fold-who')?.textContent?.trim()).toBe('Ada Testperson');
    expect(card.querySelector('.who-ring')?.textContent?.trim()).toBe('AT');

    page.travellers.at(0).patchValue({ dateOfBirth: '1990-05-17', ...passport });
    [...card.querySelectorAll<HTMLInputElement>('input[type="radio"]')]
      .find((radio) => radio.value === 'Female')!
      .click();
    fixture.detectChanges();
    expect(page.travellers.at(0).getRawValue()['gender']).toBe('Female');
    expect(card.querySelector('.age')?.textContent).toContain('36 years · Adult'); // on 26 October 2026
    expect(card.querySelector('.who-ring.complete')).not.toBeNull();

    page.contact.setValue({ email: 'ada@example.com', phone: '+21620123456' });
    type('givenNames', 'Ada');
    fixture.detectChanges();
    expect(go.classList).not.toContain('unready');
  });

  it('moves to the next field with Enter, and lets the last one continue', async () => {
    const { fixture, element } = await travellersStep();
    document.body.append(fixture.nativeElement);
    const enter = (field: HTMLElement) => {
      field.focus();
      const event = new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true });
      field.dispatchEvent(event);
      return event.defaultPrevented;
    };
    const given = element.querySelector<HTMLInputElement>('input[formcontrolname="givenNames"]')!;

    expect(enter(given)).toBe(true);
    expect(document.activeElement).toBe(element.querySelector('input[formcontrolname="surname"]'));
    expect(enter(element.querySelector<HTMLInputElement>('#contact-phone')!)).toBe(false);
    (fixture.nativeElement as HTMLElement).remove();
  });

  it('says why no saved traveller is offered when none has the right age', async () => {
    const { element } = await travellersStep({
      travellers: saved([{ ...ada, dateOfBirth: '2026-09-24' }]), // a baby, for an adult's seat
    });

    expect(boxes(element).every((b) => b.box.disabled)).toBe(true);
    expect(element.querySelector('.saved-hint')?.textContent).toContain(
      'None of your saved travellers can be used here.',
    );
    expect(element.querySelector('.saved-hint')?.textContent).toContain('12 or over');
  });

  it('says nothing about saved travellers when there are none', async () => {
    const { element } = await travellersStep();

    expect(element.querySelector('.saved-hint')).toBeNull();
  });

  it('folds a traveller away and opens it again when a detail needs correcting', async () => {
    const { fixture, page, element } = await travellersStep();
    const fold = element.querySelector<HTMLButtonElement>('fieldset.traveller .fold')!;
    const body = element.querySelector<HTMLElement>(`#${fold.getAttribute('aria-controls')}`)!;
    expect(fold.getAttribute('aria-expanded')).toBe('true');

    page.travellers.at(0).patchValue({ givenNames: 'Ada', surname: 'Testperson' });
    fold.click();
    fixture.detectChanges();
    expect(fold.getAttribute('aria-expanded')).toBe('false');
    expect(body.hidden).toBe(true);
    expect(fold.textContent).toContain('Ada Testperson');

    element.querySelector('form')!.dispatchEvent(new Event('submit')); // the date of birth is missing
    await settle();
    fixture.detectChanges();
    expect(fold.getAttribute('aria-expanded')).toBe('true');
    expect(body.hidden).toBe(false);
  });

  it('splits a stored E.164 number into its country and national number', async () => {
    const { fixture, page, element } = await travellersStep();

    page.contact.controls.phone.setValue('+447700900123');
    fixture.detectChanges();

    expect(element.querySelector('.phone .code')?.textContent).toContain('+44');
    expect(element.querySelector<HTMLInputElement>('#contact-phone')!.value).toBe('7700900123');
  });

  it('does not save with an invalid phone number', async () => {
    const { fixture, page, element } = await travellersStep();
    page.travellers.at(0).patchValue({
      givenNames: 'Ada',
      surname: 'Testperson',
      dateOfBirth: '1990-05-17',
      gender: 'Female',
    });
    page.contact.controls.email.setValue('ada@example.com');
    const number = element.querySelector<HTMLInputElement>('#contact-phone')!;
    number.value = '12';
    number.dispatchEvent(new Event('input'));

    await page.saveTravellers();
    await settle();
    fixture.detectChanges();

    http.expectNone(`/api/v1/orders/${orderId}/travellers`);
    expect(number.getAttribute('aria-invalid')).toBe('true');
    expect(element.querySelector('#contact-phone-error')!.textContent).toContain(
      'without the country code',
    );
  });

  it('checks the national part of the number is 4 to 14 digits', () => {
    const check = (value: string | null) => nationalNumber(new FormControl(value));

    expect(check('+21620123456')).toBeNull();
    expect(check('+3581812')).toEqual({ nationalNumber: true }); // Åland (+358 18): two digits only
    expect(check(null)).toBeNull(); // required reports it
    expect(check('not a number')).toBeNull(); // the E.164 rule reports it
  });

  it('offers every country for nationality and issuing country, with nothing preselected', async () => {
    const { element } = await travellersStep({ documents: true });

    for (const name of ['nationality', 'issuingCountry']) {
      const field = select(element, `select[formcontrolname="${name}"]`);
      expect(field.value).toBe('');
      const options = [...field.options].map((o) => o.value);
      expect(options[0]).toBe('');
      expect(options[1]).toBe('TN');
      expect(options.length).toBeGreaterThan(200);
    }
  });

  it('needs a passport from every flight traveller, and sends none the airline did not ask for', async () => {
    const { fixture, page, element } = await travellersStep();
    page.travellers.at(0).patchValue({
      givenNames: 'Ada',
      surname: 'Testperson',
      dateOfBirth: '1990-05-17',
      gender: 'Female',
    });
    page.contact.setValue({ email: 'ada@example.com', phone: '+21620123456' });
    expect(element.querySelector('select[formcontrolname="issuingCountry"]')).toBeNull();

    await page.saveTravellers();
    http.expectNone(`/api/v1/orders/${orderId}/travellers`); // no passport yet

    const number = element.querySelector<HTMLInputElement>(
      'input[formcontrolname="documentNumber"]',
    )!;
    number.value = 'x12 345-67';
    number.dispatchEvent(new Event('input', { bubbles: true }));
    expect(number.value).toBe('X1234567');
    expect(page.travellers.at(0).getRawValue()['documentNumber']).toBe('X1234567');
    page.travellers.at(0).patchValue({ nationality: 'TN', expiryDate: '2026-10-25' });
    await page.saveTravellers();
    fixture.detectChanges();
    http.expectNone(`/api/v1/orders/${orderId}/travellers`); // it ends the day before the trip does
    expect(element.textContent).toContain('It must be valid until the end of the trip.');

    page.travellers.at(0).patchValue({ expiryDate: '2026-10-26' });
    const saving = page.saveTravellers();
    await settle();
    const sent = http.expectOne(`/api/v1/orders/${orderId}/travellers`);
    expect(JSON.stringify(sent.request.body)).not.toContain('X1234567');
    sent.flush({ contact: {}, travellers: [] });
    await settle();
    http.expectOne('/api/v1/payments/entry').flush({
      mode: 'Unavailable',
      publishableKey: null,
      testMethods: [],
    }); // and no document request before it
    await saving;
  });

  it('refuses a passport number with anything but letters and digits', async () => {
    const { page } = await travellersStep();
    const check = (documentNumber: string) => {
      page.travellers.at(0).patchValue({ ...passport, documentNumber });
      const row = page.travellers.at(0) as unknown as FormGroup;
      return row.get('documentNumber')!.valid;
    };

    expect(check('X1234567')).toBe(true);
    expect(check('X12#4567')).toBe(false);
    expect(check('')).toBe(false);
  });

  it('links the Latin-letters hint to both name fields', async () => {
    const { element } = await travellersStep();

    const hint = element.querySelector('#names-hint-0')!;
    expect(hint.textContent).toContain('Latin letters');
    for (const name of ['givenNames', 'surname']) {
      expect(
        element.querySelector(`input[formcontrolname="${name}"]`)!.getAttribute('aria-describedby'),
      ).toBe('names-hint-0');
    }
  });

  it('prefills the contact from the profile without overwriting what was typed', async () => {
    const { fixture, page, element } = await travellersStep({
      profile: {
        displayName: null,
        contactEmail: 'profile@example.com',
        contactPhone: '+21620123456',
        updatedAt: null,
      },
      beforeAccount: (p) => p.contact.controls.email.setValue('typed@example.com'),
    });
    fixture.detectChanges();

    expect(page.contact.controls.email.value).toBe('typed@example.com');
    expect(page.contact.controls.phone.value).toBe('+21620123456');
    expect(element.querySelector<HTMLInputElement>('#contact-phone')!.value).toBe('20123456');
  });

  const boxes = (element: HTMLElement) =>
    [...element.querySelectorAll<HTMLLabelElement>('.saved')].map((label) => ({
      box: label.querySelector('input')!,
      text: [...label.querySelectorAll('strong, small')]
        .map((e) => e.textContent!.trim())
        .join(' '),
    }));

  it('ticks saved travellers into the first place of their age, fills no documents and submits nothing', async () => {
    const { fixture, page, element } = await travellersStep({
      adults: 2,
      children: 1,
      documents: true,
      travellers: saved([allegra, ada, bob]),
    });
    for (const at of [0, 1]) {
      boxes(element)[at].box.click();
      await settle();
      fixture.detectChanges();
    }

    expect(page.travellers.at(0).getRawValue()).toMatchObject({
      givenNames: 'Ada',
      surname: 'Testperson',
      dateOfBirth: '1990-05-17',
      gender: 'Female',
      documentNumber: '',
      nationality: '',
      issuingCountry: '',
      expiryDate: '',
    });
    expect(page.travellers.at(1).getRawValue()).toMatchObject({ givenNames: '' });
    expect(page.travellers.at(2).getRawValue()).toMatchObject({ givenNames: 'Allegra' }); // the child
    expect(boxes(element).map((b) => b.text)).toEqual([
      'Allegra Testperson Traveller 3',
      'Ada Testperson Traveller 1',
      'Bob Testperson Saved in your account',
    ]);
    http.expectNone(`/api/v1/orders/${orderId}/travellers`); // ticking never submits
  });

  it('empties the place again when unticked, and never overwrites a typed traveller while one is empty', async () => {
    const { fixture, page, element } = await travellersStep({
      adults: 2,
      documents: true,
      travellers: saved([ada, bob]),
    });
    page.travellers.at(0).patchValue({ givenNames: 'Typed', surname: 'Testperson' });
    const press = async () => {
      boxes(element)[0].box.click();
      await settle();
      fixture.detectChanges();
    };
    await press();
    expect(page.travellers.at(0).getRawValue()).toMatchObject({ givenNames: 'Typed' });
    expect(page.travellers.at(1).getRawValue()).toMatchObject({ givenNames: 'Ada' });

    await press();
    expect(page.travellers.at(1).getRawValue()).toMatchObject({
      givenNames: '',
      surname: '',
      dateOfBirth: '',
      gender: null,
    });
  });

  it('has no place for a third adult, or for an age nobody has on this trip', async () => {
    const { fixture, element } = await travellersStep({
      adults: 1,
      documents: true,
      travellers: saved([ada, bob, allegra]),
    });
    boxes(element)[0].box.click();
    await settle();
    fixture.detectChanges();

    expect(boxes(element).map((b) => b.box.disabled)).toEqual([false, true, true]);
    expect(boxes(element)[1].text).toContain('Untick someone to choose them');
    expect(boxes(element)[2].text).toContain('Not the age of anyone on this trip');
  });

  const complete = (page: Page) => {
    page.travellers.at(0).patchValue({
      givenNames: 'Ada',
      surname: 'Testperson',
      dateOfBirth: '1990-05-17',
      gender: 'Female',
      ...passport,
    });
    page.contact.setValue({ email: 'ada@example.com', phone: '+21620123456' });
  };
  const submit = async (
    fixture: { detectChanges(): void; whenStable(): Promise<unknown> },
    element: HTMLElement,
  ) => {
    element.querySelector('form')!.dispatchEvent(new Event('submit'));
    await fixture.whenStable();
    await settle();
  };
  const press = (element: HTMLElement, label: string) =>
    [...element.querySelectorAll<HTMLButtonElement>('app-name-check button')]
      .find((b) => b.textContent!.includes(label))!
      .click();

  it('asks whether the names match the passport before anything is sent', async () => {
    installDialogShim();
    const { fixture, page, element } = await travellersStep();
    complete(page);
    await submit(fixture, element);
    const dialog = element.querySelector('app-name-check dialog')!;
    expect(dialog.hasAttribute('open')).toBe(true);
    expect(dialog.textContent).toContain('Name exactly as on passport?');
    expect(dialog.querySelector('li')!.textContent!.replace(/\s+/g, ' ')).toContain('Testperson');
    http.expectNone(`/api/v1/orders/${orderId}/travellers`);

    press(element, 'Edit');
    expect(dialog.hasAttribute('open')).toBe(false);
    http.expectNone(`/api/v1/orders/${orderId}/travellers`);

    await submit(fixture, element);
    press(element, 'Confirm');
    await settle();
    http.expectOne(`/api/v1/orders/${orderId}/travellers`).flush({ contact: {}, travellers: [] });
    await settle();
    http.expectOne('/api/v1/payments/entry').flush(entry);
    await settle();
  });

  it('sends a frequent flyer number and invoice details only when given, and complete', async () => {
    const { fixture, page, element } = await travellersStep();
    complete(page);
    page.travellers.at(0).patchValue({ frequentFlyerAirline: 'tu' });
    const invoice = page as unknown as {
      invoiceWanted: { setValue(v: boolean): void };
      invoice: { patchValue(v: object): void };
    };
    invoice.invoiceWanted.setValue(true);

    await page.saveTravellers(); // half a number, and an empty invoice: nothing is sent
    fixture.detectChanges();
    http.expectNone(`/api/v1/orders/${orderId}/travellers`);
    expect(element.textContent).toContain('Enter the company’s name.');

    page.travellers.at(0).patchValue({ frequentFlyerNumber: 'ab12345' });
    invoice.invoice.patchValue({
      companyName: ' Testperson Trading ',
      taxId: '22AAAAA0000A1Z5',
      address: '1 Test Street',
    });
    const saving = page.saveTravellers();
    await settle();
    const sent = http.expectOne(`/api/v1/orders/${orderId}/travellers`);
    expect(sent.request.body.travellers[0].frequentFlyer).toEqual({
      airline: 'TU',
      number: 'AB12345',
    });
    expect(sent.request.body.invoice).toEqual({
      companyName: 'Testperson Trading',
      taxId: '22AAAAA0000A1Z5',
      address: '1 Test Street',
      region: null,
    });
    sent.flush({ contact: {}, travellers: [] });
    await settle();
    http.expectOne('/api/v1/payments/entry').flush(entry);
    await saving;
  });

  for (const [label, travellers] of [
    ['fails', 500],
    ['is refused (401)', 401],
    ['is empty', saved([])],
  ] as const) {
    it(`offers no saved travellers when the saved-traveller list ${label}, and the form still completes`, async () => {
      const { page, element } = await travellersStep({ profile: 401, travellers });

      expect(element.querySelector('.saved-list')).toBeNull();
      expect(page.contact.controls.email.value).toBe('');
      page.travellers.at(0).patchValue({
        givenNames: 'Ada',
        surname: 'Testperson',
        dateOfBirth: '1990-05-17',
        gender: 'Female',
        ...passport,
      });
      page.contact.setValue({ email: 'ada@example.com', phone: '+21620123456' });
      const saving = page.saveTravellers();
      await settle();
      http.expectOne(`/api/v1/orders/${orderId}/travellers`).flush({ contact: {}, travellers: [] });
      await settle();
      http.expectOne('/api/v1/payments/entry').flush(entry);
      await saving;
    });
  }
});
