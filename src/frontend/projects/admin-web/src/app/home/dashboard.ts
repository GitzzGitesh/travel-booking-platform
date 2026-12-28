import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  Api,
  getOperationsQueueCounts,
  listAttemptLimitReviews,
  listPaymentsOutboxDeadLetters,
} from '@travel-booking/admin-api-client';
import type { OperationsQueueCounts } from '@travel-booking/admin-api-client';
import { StaffSession } from '../staff-session';

/** A count still loading, known (with "+" when it is a full first page only), or not available to show. */
type Count =
  { kind: 'loading' } | { kind: 'known'; value: number; more?: boolean } | { kind: 'unavailable' };

interface Tile {
  readonly id: string;
  readonly label: string;
  readonly link: string;
  readonly queryParams?: Record<string, string>;
  readonly count: Count;
}

/** The payments dead letters the dashboard reads: one page; a full page shows as "50+". */
const deadLetterPage = 50;

/**
 * BO-1 (ADM-08, light): how much is waiting in each queue, each tile linking to its list. A tile shows only with the
 * permission of the list it opens (the server leaves out counts the caller may not list); a count that cannot be loaded
 * says so on its own tile and never hides the others.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  selector: 'adm-dashboard',
  template: `
    @if (tiles().length > 0) {
      <section aria-labelledby="dashboard-title">
        <h2 id="dashboard-title">Waiting for a decision</h2>
        <p class="visually-hidden" aria-live="polite">{{ announcement() }}</p>
        <ul class="queue-tiles">
          @for (tile of tiles(); track tile.id) {
            <li>
              <a
                class="queue-tile"
                [attr.data-tile]="tile.id"
                [routerLink]="tile.link"
                [queryParams]="tile.queryParams"
              >
                @switch (tile.count.kind) {
                  @case ('known') {
                    <span class="queue-count" [class.queue-count-zero]="tile.count.value === 0"
                      >{{ tile.count.value }}{{ tile.count.more ? '+' : '' }}</span
                    >
                  }
                  @case ('loading') {
                    <span class="queue-count queue-count-zero" aria-hidden="true">…</span>
                  }
                  @case ('unavailable') {
                    <span class="queue-unavailable">Count unavailable</span>
                  }
                }
                <span class="queue-label">{{ tile.label }}</span>
              </a>
            </li>
          }
        </ul>
      </section>
    }
  `,
  styles: `
    .queue-tiles {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(12rem, 1fr));
      gap: var(--space-3);
      margin: 0 0 var(--space-5);
      padding: 0;
      list-style: none;
    }
    .queue-tile {
      display: flex;
      flex-direction: column;
      gap: var(--space-1);
      block-size: 100%;
      padding: var(--space-4);
      border: 1px solid var(--color-line);
      border-radius: var(--radius-md);
      background: var(--color-surface);
      color: var(--color-ink);
      text-decoration: none;
    }
    .queue-tile:hover .queue-label {
      text-decoration: underline;
    }
    .queue-count {
      font-size: var(--text-2xl);
      font-weight: 700;
      font-variant-numeric: tabular-nums;
      line-height: 1.1;
    }
    .queue-count-zero {
      color: var(--color-muted);
    }
    .queue-unavailable {
      color: var(--color-muted);
      font-weight: 600;
    }
    .queue-label {
      font-weight: 600;
    }
  `,
})
export class Dashboard {
  private readonly api = inject(Api);
  private readonly session = inject(StaffSession);

  private readonly orderCounts = signal<OperationsQueueCounts | 'loading' | 'unavailable'>(
    'loading',
  );
  private readonly attemptReviews = signal<Count>({ kind: 'loading' });
  private readonly paymentDeadLetters = signal<Count>({ kind: 'loading' });

  protected readonly tiles = computed<Tile[]>(() => {
    const tiles: Tile[] = [];
    const can = (permission: string) => this.session.can(permission);
    if (can('orders.read')) {
      const queue = (
        id: string,
        label: string,
        count: (c: OperationsQueueCounts) => number,
      ): Tile => ({
        id,
        label,
        link: '/orders',
        queryParams: { queue: id },
        count: this.fromOrders(count),
      });
      tiles.push(
        queue('ManualReview', 'Manual review', (c) => c.manualReview),
        queue(
          'PendingConfirmation',
          'Awaiting supplier confirmation',
          (c) => c.pendingConfirmation,
        ),
        queue('Booking', 'Booking in progress', (c) => c.booking),
        queue('CancellationPending', 'Cancelling at the supplier', (c) => c.cancellationPending),
        queue('BookedAfterRelease', 'Booked after release', (c) => c.bookedAfterRelease),
      );
    }
    if (can('refunds.request')) {
      tiles.push({
        id: 'cancellation-requests',
        label: 'Cancellation requests',
        link: '/cancellation-requests',
        count: this.fromOrders((c) => c.openCancellationRequests),
      });
    }
    if (can('refunds.approve')) {
      tiles.push({
        id: 'refund-cases',
        label: 'Refunds to approve',
        link: '/refund-cases',
        count: this.fromOrders((c) => c.refundsAwaitingApproval),
      });
    }
    if (can('payments.read')) {
      tiles.push({
        id: 'attempt-limit-reviews',
        label: 'Payment attempt reviews',
        link: '/payments/attempt-limit-reviews',
        count: this.attemptReviews(),
      });
    }
    if (can('outbox.read')) {
      tiles.push({
        id: 'outbox',
        label: 'Undelivered messages',
        link: '/outbox',
        count: this.undelivered(),
      });
    }
    return tiles;
  });

  /** Said once the counts are in, so a screen reader hears that the numbers changed. */
  protected readonly announcement = computed(() =>
    this.tiles().some((tile) => tile.count.kind === 'loading') ? '' : 'Queue counts loaded.',
  );

  constructor() {
    if (this.session.can('orders.read')) {
      void this.load(
        () => this.api.invoke(getOperationsQueueCounts),
        (counts) => this.orderCounts.set(counts),
        () => this.orderCounts.set('unavailable'),
      );
    }
    if (this.session.can('payments.read')) {
      void this.load(
        () => this.api.invoke(listAttemptLimitReviews),
        (entries) => this.attemptReviews.set({ kind: 'known', value: entries.length }),
        () => this.attemptReviews.set({ kind: 'unavailable' }),
      );
    }
    if (this.session.can('outbox.read')) {
      void this.load(
        () => this.api.invoke(listPaymentsOutboxDeadLetters, { limit: deadLetterPage }),
        (page) =>
          this.paymentDeadLetters.set({
            kind: 'known',
            value: page.messages.length,
            more: page.nextCursor !== null,
          }),
        () => this.paymentDeadLetters.set({ kind: 'unavailable' }),
      );
    }
  }

  private fromOrders(count: (counts: OperationsQueueCounts) => number | null): Count {
    const counts = this.orderCounts();
    if (counts === 'loading' || counts === 'unavailable') {
      return { kind: counts };
    }
    const value = count(counts);
    // A null count is one the server would not give this account: the tile is shown only with the permission, so
    // this means the permission changed since sign-in.
    return value === null ? { kind: 'unavailable' } : { kind: 'known', value };
  }

  /** Orders' and Payments' dead letters together; either one failing makes the total unknown. */
  private undelivered(): Count {
    const orders = this.fromOrders((c) => c.outboxDeadLetters);
    const payments = this.paymentDeadLetters();
    if (orders.kind === 'unavailable' || payments.kind === 'unavailable') {
      return { kind: 'unavailable' };
    }
    if (orders.kind === 'loading' || payments.kind === 'loading') {
      return { kind: 'loading' };
    }
    return { kind: 'known', value: orders.value + payments.value, more: payments.more };
  }

  private async load<T>(
    call: () => Promise<T>,
    loaded: (value: T) => void,
    failed: () => void,
  ): Promise<void> {
    try {
      loaded(await call());
    } catch {
      failed();
    }
  }
}
