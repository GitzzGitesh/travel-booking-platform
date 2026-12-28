import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { settle, staffTestProviders } from '../testing';
import { Dashboard } from './dashboard';

const counts = {
  manualReview: 3,
  pendingConfirmation: 1,
  booking: 0,
  cancellationPending: 0,
  bookedAfterRelease: 2,
  openCancellationRequests: 4,
  refundsAwaitingApproval: null,
  outboxDeadLetters: 1,
};

describe('Dashboard', () => {
  let http: HttpTestingController;

  async function render(permissions: string[]) {
    TestBed.configureTestingModule({ providers: staffTestProviders(permissions) });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(Dashboard);
    fixture.detectChanges();
    await Promise.resolve();
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  const tile = (element: HTMLElement, id: string) =>
    element.querySelector<HTMLAnchorElement>(`[data-tile="${id}"]`);

  afterEach(() => http.verify());

  // BO-1: each tile shows only with the permission of the list it opens, and links to that list.
  it('shows the order queues with their counts and links, and no tile without its permission', async () => {
    const { fixture, element } = await render(['orders.read', 'refunds.request']);
    http.expectOne('/api/admin/v1/orders/queue-counts').flush(counts);
    http.expectNone('/api/admin/v1/payments/attempt-limit-reviews');
    await settle(fixture);

    expect(tile(element, 'ManualReview')?.textContent).toContain('3');
    expect(tile(element, 'ManualReview')?.textContent).toContain('Manual review');
    expect(tile(element, 'PendingConfirmation')?.getAttribute('href')).toBe(
      '/orders?queue=PendingConfirmation',
    );
    expect(tile(element, 'cancellation-requests')?.textContent).toContain('4');
    expect(tile(element, 'cancellation-requests')?.getAttribute('href')).toBe(
      '/cancellation-requests',
    );
    expect(tile(element, 'refund-cases')).toBeNull();
    expect(tile(element, 'attempt-limit-reviews')).toBeNull();
    expect(tile(element, 'outbox')).toBeNull();
    expect(element.querySelector('[aria-live]')?.textContent).toContain('Queue counts loaded.');
  });

  it('shows nothing, and asks the server nothing, without any queue permission', async () => {
    const { fixture, element } = await render(['pricing.read']);
    await settle(fixture);
    expect(element.querySelector('.queue-tiles')).toBeNull();
  });

  it('says a count is unavailable on its own tile when its call fails, and keeps the others', async () => {
    const { fixture, element } = await render(['orders.read', 'payments.read', 'outbox.read']);
    http
      .expectOne('/api/admin/v1/orders/queue-counts')
      .flush(null, { status: 500, statusText: 'Error' });
    http.expectOne('/api/admin/v1/payments/attempt-limit-reviews').flush([{}, {}]);
    http
      .expectOne((r) => r.url === '/api/admin/v1/outbox/payments/dead-letters')
      .flush({ messages: [], nextCursor: null });
    await settle(fixture);

    expect(tile(element, 'ManualReview')?.textContent).toContain('Count unavailable');
    expect(tile(element, 'attempt-limit-reviews')?.textContent).toContain('2');
    expect(tile(element, 'attempt-limit-reviews')?.textContent).not.toContain('unavailable');
    // The undelivered total needs both outboxes: Orders' count failed, so it is unknown too.
    expect(tile(element, 'outbox')?.textContent).toContain('Count unavailable');
  });

  it('adds both outboxes and marks a full payments page with a plus', async () => {
    const { fixture, element } = await render(['orders.read', 'outbox.read']);
    http.expectOne('/api/admin/v1/orders/queue-counts').flush(counts);
    const deadLetters = http.expectOne(
      (r) => r.url === '/api/admin/v1/outbox/payments/dead-letters',
    );
    expect(deadLetters.request.params.get('limit')).toBe('50');
    deadLetters.flush({ messages: [{}, {}], nextCursor: 'more' });
    await settle(fixture);

    expect(tile(element, 'outbox')?.querySelector('.queue-count')?.textContent?.trim()).toBe('3+');
  });
});
