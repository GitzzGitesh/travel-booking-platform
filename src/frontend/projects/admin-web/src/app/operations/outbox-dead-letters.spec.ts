import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { button, fillAndSubmit, settle, staffTestProviders } from '../testing';
import { OutboxDeadLetters } from './outbox-dead-letters';

const letter = {
  messageId: '7a1c0000-0000-4000-8000-0000000000d1',
  type: 'orders.OrderPaymentCaptureRequested',
  occurredAt: '2026-10-01T08:30:00+00:00',
  failedAt: '2026-10-01T09:30:00+00:00',
  attempts: 10,
  lastError: 'TimeoutException',
  correlationId: 'corr-1',
  orderId: '3f0c6b9e-1d2a-4c55-9f86-000000000001',
};

// ADR 0040: staff list the outbox's given-up messages per module and replay one with a ticket reference.
describe('OutboxDeadLetters', () => {
  let http: HttpTestingController;

  afterEach(() => http.verify());

  async function render(permissions: string[]) {
    TestBed.configureTestingModule({ providers: staffTestProviders(permissions) });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(OutboxDeadLetters);
    await Promise.resolve();
    http
      .expectOne('/api/admin/v1/outbox/orders/dead-letters')
      .flush({ messages: [letter], nextCursor: null });
    await settle(fixture);
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  it('lists the given-up messages, with a link to the order, and switches to Payments', async () => {
    const { fixture, element } = await render(['outbox.read', 'outbox.replay', 'orders.read']);

    const row = element.querySelector('tbody tr')!;
    expect(row.textContent).toContain('orders.OrderPaymentCaptureRequested');
    expect(row.textContent).toContain('TimeoutException');
    expect(row.textContent).toContain('10');
    expect(row.querySelector('a')?.getAttribute('href')).toBe(`/orders/${letter.orderId}`);

    button(element, 'Payments').click();
    await Promise.resolve();
    http
      .expectOne('/api/admin/v1/outbox/payments/dead-letters')
      .flush({ messages: [], nextCursor: null });
    await settle(fixture);
    expect(element.querySelector('caption')?.textContent).toContain('Payments');
    expect(element.querySelector('tbody')?.textContent).toContain('No undelivered messages.');
  });

  it('replays a message with a reason, and reads the list again', async () => {
    const { fixture, element } = await render(['outbox.read', 'outbox.replay']);

    button(element, 'Replay…').click();
    await settle(fixture);
    const form = element.querySelector('section[aria-labelledby=replay-heading] form')!;

    fillAndSubmit(form as HTMLFormElement, { reason: '#' }); // refused before sending
    await settle(fixture);
    expect(form.querySelector('input')?.getAttribute('aria-invalid')).toBe('true');

    fillAndSubmit(form as HTMLFormElement, { reason: 'INC-1234' });
    await Promise.resolve();
    const replay = http.expectOne(
      `/api/admin/v1/outbox/orders/dead-letters/${letter.messageId}/replay`,
    );
    expect(replay.request.method).toBe('POST');
    expect(replay.request.body).toEqual({ reason: 'INC-1234' });
    replay.flush(
      { messageId: letter.messageId, type: letter.type, nextAttemptAt: '2026-10-02T10:00:00Z' },
      { status: 202, statusText: 'Accepted' },
    );
    await settle(fixture);
    http
      .expectOne('/api/admin/v1/outbox/orders/dead-letters')
      .flush({ messages: [], nextCursor: null });
    await settle(fixture);

    expect(element.querySelector('[role="status"]')?.textContent).toContain(
      'Replayed: orders.OrderPaymentCaptureRequested is delivered again from 2026-10-02 10:00 UTC',
    );
    expect(element.querySelector('tbody')?.textContent).toContain('No undelivered messages.');
  });

  it('shows a 409 when the message was replayed or delivered already', async () => {
    const { fixture, element } = await render(['outbox.read', 'outbox.replay']);

    button(element, 'Replay…').click();
    await settle(fixture);
    fillAndSubmit(
      element.querySelector('section[aria-labelledby=replay-heading] form') as HTMLFormElement,
      { reason: 'INC-1235' },
    );
    await Promise.resolve();
    http
      .expectOne(`/api/admin/v1/outbox/orders/dead-letters/${letter.messageId}/replay`)
      .flush(
        { type: 'not-dead-lettered', state: 'Pending' },
        { status: 409, statusText: 'Conflict' },
      );
    await settle(fixture);
    http
      .expectOne('/api/admin/v1/outbox/orders/dead-letters')
      .flush({ messages: [], nextCursor: null });
    await settle(fixture);

    expect(element.querySelector('.alert-error')?.textContent).toContain(
      'no longer given up on (now Pending)',
    );
  });

  it('hides replay without the permission, and the order link without orders.read', async () => {
    const { element } = await render(['outbox.read']);

    expect(button(element, 'Replay')).toBeUndefined();
    expect(element.querySelector('tbody a')).toBeNull();
    expect(element.querySelector('tbody')?.textContent).toContain(letter.orderId);
  });
});
