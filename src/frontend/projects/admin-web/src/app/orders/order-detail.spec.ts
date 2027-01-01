import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { button, fillAndSubmit, settle, staffTestProviders } from '../testing';
import { MoneyPipe } from '../shared/money';
import { OrderDetail } from './order-detail';

const orderId = '3f0c6b9e-1d2a-4c55-9f86-000000000001';
const detail = (
  itemStatus: string,
  stays: object[] = [],
  tickets: object = {},
  orderFields: object = {},
) => ({
  order: {
    orderId,
    customerId: 'c1',
    createdAt: '2026-10-01T08:30:00+00:00',
    status: 'Pending',
    paymentId: '7a1c0000-0000-4000-8000-000000000009',
    items: [
      {
        itemId: 'i1',
        status: itemStatus,
        bookingReference: null,
        bookingStartedAt: null,
        providerId: 'mock',
        selectedOfferId: 's1',
        ticketing: null,
        agreedPrice: { amount: '120.00', currency: 'XTS' },
        product: stays.length ? 'Hotel' : 'Flight',
        ...tickets,
      },
    ],
    ...orderFields,
  },
  timeline: [],
  stays,
});

describe('OrderDetail', () => {
  let http: HttpTestingController;

  async function render(
    permissions: string[],
    itemStatus = 'ManualReview',
    stays: object[] = [],
    tickets: object = {},
    orderFields: object = {},
  ) {
    TestBed.configureTestingModule({ providers: staffTestProviders(permissions) });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(OrderDetail);
    fixture.componentRef.setInput('orderId', orderId);
    fixture.detectChanges();
    await Promise.resolve();
    http
      .expectOne(`/api/admin/v1/orders/${orderId}`)
      .flush(detail(itemStatus, stays, tickets, orderFields));
    await settle(fixture);
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  // ADR 0038: staff see each item's net supplier price, markup, service fee and the rule that priced it.
  it('shows the price make-up per item, with the pricing rule', async () => {
    const { element } = await render(['orders.read'], 'Confirmed', [], {
      agreedPrice: { amount: '116.000', currency: 'TND' },
      price: {
        supplierPrice: { amount: '110.000', currency: 'TND' },
        markup: { amount: '11.000', currency: 'TND' },
        serviceFee: { amount: '5.000', currency: 'TND' },
        discount: { amount: '10.000', currency: 'TND' },
        promoCode: 'SUMMER10',
        total: { amount: '116.000', currency: 'TND' },
        pricingRuleId: '7a1c0000-0000-4000-8000-0000000000b1',
        pricingRuleVersion: 2,
      },
    });
    const table = element.querySelector('table[aria-label="Price make-up per item"]');
    expect(table).not.toBeNull();
    const cells = Array.from(table!.querySelectorAll('tbody td')).map((cell) =>
      cell.textContent!.trim().replace(/[\n ]+/g, ' '),
    );
    const money = new MoneyPipe();
    expect(cells).toEqual([
      'i1',
      money.transform({ amount: '110.000', currency: 'TND' }),
      money.transform({ amount: '11.000', currency: 'TND' }),
      money.transform({ amount: '5.000', currency: 'TND' }),
      `−${money.transform({ amount: '10.000', currency: 'TND' })} (SUMMER10)`,
      money.transform({ amount: '116.000', currency: 'TND' }),
      '7a1c0000-0000-4000-8000-0000000000b1 v2',
    ]);
  });

  it('says no rule priced an item without charges, and hides the make-up when the server sends none', async () => {
    const unpriced = await render(['orders.read'], 'Confirmed', [], {
      price: {
        supplierPrice: { amount: '120.00', currency: 'XTS' },
        markup: { amount: '0.00', currency: 'XTS' },
        serviceFee: { amount: '0.00', currency: 'XTS' },
        total: { amount: '120.00', currency: 'XTS' },
        pricingRuleId: null,
        pricingRuleVersion: null,
      },
    });
    expect(
      unpriced.element.querySelector('table[aria-label="Price make-up per item"]')?.textContent,
    ).toContain('None (no charges)');
    TestBed.resetTestingModule();
    const none = await render(['orders.read'], 'Confirmed');
    expect(none.element.querySelector('table[aria-label="Price make-up per item"]')).toBeNull();
  });

  // ADR 0036: operations see a flight's issued tickets, or when the supplier's ticketing deadline falls.
  it('shows issued ticket numbers, or the ticketing deadline while they are not issued', async () => {
    const issued = await render(['orders.read'], 'Fulfilled', [], {
      ticketNumbers: ['9990000000001', '9990000000002'],
    });
    expect(issued.element.querySelector('tbody')?.textContent).toContain(
      '9990000000001, 9990000000002',
    );
    expect(issued.element.querySelector('tbody .badge-success')?.textContent).toContain(
      'Fulfilled',
    );
    TestBed.resetTestingModule();

    const awaiting = await render(['orders.read'], 'Ticketing', [], {
      ticketNumbers: [],
      ticketingDeadline: '2026-10-02T08:30:00+00:00',
    });
    expect(awaiting.element.querySelector('tbody')?.textContent).toContain(
      'Not issued; due by 2026-10-02 08:30 UTC',
    );
    expect(awaiting.element.querySelector('tbody .badge-attention')?.textContent).toContain(
      'Ticketing',
    );
  });

  // ADR 0030: operations see a hotel item's stay and the cancellation terms the customer agreed to.
  it('shows a hotel stay with its dates, room and agreed cancellation terms', async () => {
    const stay = {
      itemId: 'i1',
      hotel: 'Mock Central Hotel',
      address: '1 Mock Street',
      cityCode: 'PAR',
      countryCode: 'ZZ',
      checkIn: '2026-11-10',
      checkOut: '2026-11-13',
      nights: 3,
      room: 'Double room',
      board: 'Breakfast',
      timeZone: 'UTC',
      booked: true,
      agreedCancellation: {
        refundable: true,
        freeCancellationUntil: '2026-11-08T12:00:00+00:00',
        penaltyAfterDeadline: { amount: '120', currency: 'XTS' },
      },
    };
    const { element } = await render(['orders.read'], 'Confirmed', [stay]);

    const section = element.querySelector('#stay-i1')!.closest('section')!;
    expect(section.textContent).toContain('Mock Central Hotel, 1 Mock Street (PAR, ZZ)');
    expect(section.textContent).toContain('2026-11-10 to 2026-11-13 (3 nights)');
    expect(section.textContent).toContain('Free until 2026-11-08 12:00 UTC');
    expect(section.textContent).toContain(
      `${new MoneyPipe().transform({ amount: '120', currency: 'XTS' })} is kept`,
    );
    expect(element.querySelector('tbody')?.textContent).toContain('Hotel');
  });

  afterEach(() => http.verify());

  it('offers the supplier check for an item in manual review and reports a settled outcome', async () => {
    const { fixture, element } = await render(['orders.read', 'bookings.review.resolve']);
    const form = element.querySelector('#review-i1')!.closest('section')!.querySelector('form')!;

    fillAndSubmit(form, { reason: 'TICKET-42' });
    await Promise.resolve();
    const check = http.expectOne(`/api/admin/v1/orders/${orderId}/items/i1/review-checks`);
    expect(check.request.method).toBe('POST');
    expect(check.request.body).toEqual({ reason: 'TICKET-42' });
    check.flush({ orderId, itemId: 'i1', itemStatus: 'Confirmed', resolved: true });
    await settle(fixture);
    http.expectOne(`/api/admin/v1/orders/${orderId}`).flush(detail('Confirmed'));
    await settle(fixture);

    expect(element.querySelector('[role="status"]')?.textContent).toContain('now Confirmed');
    expect(element.querySelector('#review-i1')).toBeNull(); // settled: no longer offered
  });

  it('says when the booking left review meanwhile', async () => {
    const { fixture, element } = await render(['orders.read', 'bookings.review.resolve']);
    const form = element.querySelector('#review-i1')!.closest('section')!.querySelector('form')!;

    fillAndSubmit(form, { reason: 'TICKET-43' });
    await Promise.resolve();
    http
      .expectOne(`/api/admin/v1/orders/${orderId}/items/i1/review-checks`)
      .flush(
        { type: 'not-in-review', itemStatus: 'Failed' },
        { status: 409, statusText: 'Conflict' },
      );
    await settle(fixture);

    expect(element.querySelector('.alert-error')?.textContent).toContain('now Failed');
  });

  it('never sends a reason the server would refuse', async () => {
    const { fixture, element } = await render(['orders.read', 'bookings.review.resolve']);
    const form = element.querySelector('#review-i1')!.closest('section')!.querySelector('form')!;

    fillAndSubmit(form, { reason: '#' });
    await settle(fixture);

    expect(form.querySelector('input')?.getAttribute('aria-invalid')).toBe('true');
  });

  it('records a cancellation at the supplier with its reference, and never an incomplete acceptance', async () => {
    const { fixture, element } = await render(['orders.read', 'bookings.review.resolve']);
    const form = element.querySelector('adm-review-outcome-form form') as HTMLFormElement;

    fillAndSubmit(form, { supplierReference: 'DESK-9', reason: 'TICKET-44' });
    await Promise.resolve();
    const outcome = http.expectOne(`/api/admin/v1/orders/${orderId}/items/i1/review-outcomes`);
    expect(outcome.request.body).toEqual({
      outcome: 'CancelledAtSupplier',
      supplierReference: 'DESK-9',
      reason: 'TICKET-44',
      sameTravellersAndFlights: false,
      priceNotAboveAgreed: false,
    });
    outcome.flush({ orderId, itemId: 'i1', itemStatus: 'Failed', resolved: true });
    await settle(fixture);
    http.expectOne(`/api/admin/v1/orders/${orderId}`).flush(detail('Failed'));
    await settle(fixture);
    expect(element.querySelector('[role="status"]')?.textContent).toContain('now Failed');
  });

  it('accepts only with both confirmations', async () => {
    const { fixture, element } = await render(['orders.read', 'bookings.review.resolve']);
    const form = element.querySelector('adm-review-outcome-form form') as HTMLFormElement;
    (form.querySelectorAll('input[type="radio"]')[1] as HTMLInputElement).dispatchEvent(
      new Event('change'),
    );
    await settle(fixture);

    fillAndSubmit(form, { reason: 'TICKET-45' }); // nothing confirmed: not sent
    await settle(fixture);

    expect(form.textContent).toContain('Accept only when both are true');
  });

  // ADR 0040: a flight found booked after the payment hold was released is cancelled through the supplier, never accepted.
  describe('late booking banner, cancel action; accept hidden after release', () => {
    const late = { bookedAfterReleaseAt: '2026-10-01T09:30:00+00:00', bookingReference: 'LATE01' };
    const released = {
      status: 'Failed',
      paymentSettlementRequestedAt: '2026-10-01T09:00:00+00:00',
    };

    it('shows the banner and cancels at the supplier, with no acceptance and no desk record', async () => {
      const { fixture, element } = await render(
        ['orders.read', 'bookings.review.resolve'],
        'ManualReview',
        [],
        late,
        released,
      );

      expect(element.querySelector('.late-booking')?.textContent).toContain(
        'booked at the supplier after the payment hold was released; never charged',
      );
      expect(element.textContent).not.toContain('Accept as booked');
      expect(element.querySelector('adm-review-outcome-form')).toBeNull();

      const form = button(element, 'Cancel at the supplier').closest('form')!;
      fillAndSubmit(form, { reason: 'TICKET-50' });
      await Promise.resolve();
      const cancel = http.expectOne(
        `/api/admin/v1/orders/${orderId}/items/i1/supplier-cancellations`,
      );
      expect(cancel.request.method).toBe('POST');
      expect(cancel.request.body).toEqual({ reason: 'TICKET-50' });
      cancel.flush(
        { orderId, itemId: 'i1', status: 'CancellationPending' },
        { status: 202, statusText: 'Accepted' },
      );
      await settle(fixture);
      http
        .expectOne(`/api/admin/v1/orders/${orderId}`)
        .flush(detail('CancellationPending', [], late, released));
      await settle(fixture);

      expect(element.querySelector('[role="status"]')?.textContent).toContain(
        'Cancellation sent to the supplier',
      );
      expect(button(element, 'Cancel at the supplier')).toBeUndefined();
    });

    it('says when the late booking no longer awaits a decision', async () => {
      const { fixture, element } = await render(
        ['orders.read', 'bookings.review.resolve'],
        'ManualReview',
        [],
        late,
        released,
      );
      fillAndSubmit(button(element, 'Cancel at the supplier').closest('form')!, {
        reason: 'TICKET-51',
      });
      await Promise.resolve();
      http
        .expectOne(`/api/admin/v1/orders/${orderId}/items/i1/supplier-cancellations`)
        .flush(
          { type: 'not-booked-after-release', itemStatus: 'Cancelled' },
          { status: 409, statusText: 'Conflict' },
        );
      await settle(fixture);

      expect(element.querySelector('.alert-error')?.textContent).toContain('now Cancelled');
    });

    it('offers the desk record once the supplier refused, still without acceptance', async () => {
      const { element } = await render(
        ['orders.read', 'bookings.review.resolve'],
        'ManualReview',
        [],
        { ...late, supplierCancellationRefused: true },
        released,
      );

      expect(button(element, 'Cancel at the supplier')).toBeUndefined();
      const outcome = element.querySelector('adm-review-outcome-form')!;
      expect(outcome.textContent).toContain('Cancelled at the supplier');
      expect(outcome.textContent).not.toContain('Accept as booked');
    });

    it('offers acceptance while the hold is still held', async () => {
      const { element } = await render(
        ['orders.read', 'bookings.review.resolve'],
        'ManualReview',
        [],
        late,
      );

      expect(element.querySelector('.late-booking')?.textContent).toContain(
        'payment hold is still held',
      );
      const outcome = element.querySelector('adm-review-outcome-form')!;
      expect(outcome.textContent).toContain('Accept as booked');
      expect(outcome.textContent).not.toContain('Cancelled at the supplier');
    });
  });

  it('offers only what the permissions allow', async () => {
    const { element } = await render(['orders.read']);

    expect(element.querySelector('#review-i1')).toBeNull();
    expect(element.querySelector('#legal-hold')).toBeNull();
    expect(element.querySelector('dd a')).toBeNull(); // no payments.read: the payment id is not a link
  });
  // BO-1: a staff actor on the timeline shows the person's name from the staff directory, beside the id.
  it('shows a staff actor by name on the timeline, and the id alone when no name is recorded', async () => {
    TestBed.configureTestingModule({ providers: staffTestProviders(['orders.read']) });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(OrderDetail);
    fixture.componentRef.setInput('orderId', orderId);
    fixture.detectChanges();
    await Promise.resolve();
    const entry = {
      at: '2026-10-01T08:31:00+00:00',
      fromStatus: 'ManualReview',
      toStatus: 'Confirmed',
      itemId: 'i1',
      reason: 'TICKET-1',
      correlationId: null,
      providerReference: null,
    };
    http.expectOne(`/api/admin/v1/orders/${orderId}`).flush({
      ...detail('Confirmed'),
      timeline: [
        { ...entry, actor: 'staff:a1', actorName: 'Local staff a1' },
        { ...entry, actor: 'staff:b2', actorName: null },
      ],
    });
    await settle(fixture);
    const rows = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('tbody tr'),
    ).filter((row) => row.textContent?.includes('TICKET-1'));
    expect(rows[0].textContent).toContain('Local staff a1 (staff:a1)');
    expect(rows[1].textContent).not.toContain('Local staff');
    expect(rows[1].textContent).toContain('staff:b2');
  });
});
