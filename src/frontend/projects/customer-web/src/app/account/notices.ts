import { Injectable, computed, effect, inject, signal } from '@angular/core';
import {
  Api,
  listMyOrders,
  listReadNotices,
  markNoticesRead,
  type OrderResponse,
} from '@travel-booking/api-client';
import { CustomerSession } from '../customer-session';
import { formatMoney } from '../flights/flight-format';
import type { IconName } from '../ui/icon';

export type NoticeKind = 'booking' | 'refund' | 'schedule' | 'offer';

export interface Notice {
  /** Names one change of one booking, so a later change is a new, unread notice. */
  readonly key: string;
  readonly kind: NoticeKind;
  readonly icon: IconName;
  readonly title: string;
  readonly text: string;
  /** When it happened; null when the booking does not say. */
  readonly at: string | null;
  readonly orderId: string;
}

/** "TUN to CDG", or the hotel's name. */
export function tripName(order: OrderResponse): string {
  const item = order.items[0];
  const segments = item?.flight?.legs?.[0]?.segments;
  return segments?.length
    ? `${segments[0].origin} to ${segments[segments.length - 1].destination}`
    : (item?.hotel?.hotel ?? 'your trip');
}

/** What a booking has to tell, from its state now: our team's changes show as soon as the booking has them. */
export function noticesOf(order: OrderResponse): Notice[] {
  const trip = tripName(order);
  const notices: Notice[] = [];
  const add = (
    key: string,
    kind: NoticeKind,
    icon: IconName,
    title: string,
    text: string,
    at: string | null,
  ) => notices.push({ key, kind, icon, title, text, at, orderId: order.orderId });

  for (const refund of order.refunds ?? []) {
    const key = `refund:${refund.refundId}:${refund.status}`;
    const amount = refund.amount ? formatMoney(refund.amount) : 'Your money';
    switch (refund.status) {
      case 'Refunded':
        add(
          key,
          'refund',
          'wallet',
          'Refund sent',
          `${amount} for ${trip} went back to your card.`,
          refund.refundedAt ?? refund.openedAt,
        );
        break;
      case 'Processing':
        add(
          key,
          'refund',
          'wallet',
          'Refund on its way',
          `We are processing your refund for ${trip}.`,
          refund.openedAt,
        );
        break;
      case 'Delayed':
        add(
          key,
          'refund',
          'clock',
          'Refund delayed',
          `Your refund for ${trip} takes longer. Our team will contact you.`,
          refund.openedAt,
        );
        break;
      case 'NoRefund':
        add(
          key,
          'refund',
          'info',
          'Nothing to refund',
          `There is nothing to refund for ${trip}.`,
          refund.openedAt,
        );
        break;
    }
  }

  const request = order.cancellationRequest;
  if (request?.status === 'Open') {
    add(
      `cancellation:${request.requestId}:Open`,
      'booking',
      'clock',
      'Cancellation asked for',
      `Our team is handling your request for ${trip}.`,
      request.requestedAt,
    );
  } else if (request?.status === 'Declined') {
    add(
      `cancellation:${request.requestId}:Declined`,
      'booking',
      'info',
      'We could not cancel',
      `${trip} stays booked. Our team will contact you.`,
      request.resolvedAt ?? request.requestedAt,
    );
  }

  const key = `booking:${order.orderId}:${order.status}`;
  switch (order.status) {
    case 'Confirmed':
      add(
        key,
        'booking',
        'check',
        'Booking confirmed',
        `${trip} is booked. Your documents are ready.`,
        order.createdAt,
      );
      break;
    case 'PartiallyConfirmed':
      add(
        key,
        'booking',
        'check',
        'Part of your trip is booked',
        `See what is booked for ${trip}.`,
        order.createdAt,
      );
      break;
    case 'Cancelled':
      add(
        key,
        'booking',
        'cancel',
        'Booking cancelled',
        `${trip} is cancelled.`,
        request?.resolvedAt ?? null,
      );
      break;
    case 'Failed':
      add(
        key,
        'booking',
        'cancel',
        'Not booked',
        `We could not book ${trip}. You were not charged.`,
        order.createdAt,
      );
      break;
  }
  return notices;
}

/** The signed-in customer's notices, made from their latest bookings, and which of them they have read (ADR 0062). */
@Injectable({ providedIn: 'root' })
export class Notices {
  private readonly api = inject(Api);
  private readonly session = inject(CustomerSession);

  private readonly all = signal<readonly Notice[] | null>(null);
  private readonly read = signal<ReadonlySet<string>>(new Set());
  readonly list = this.all.asReadonly();
  readonly failed = signal(false);
  readonly unread = computed(
    () => (this.all() ?? []).filter((n) => !this.read().has(n.key)).length,
  );

  private readonly clearOnSignOut = effect(() => {
    if (this.session.state().kind === 'signed-out') {
      this.all.set(null);
      this.read.set(new Set());
    }
  });

  isRead(notice: Notice): boolean {
    return this.read().has(notice.key);
  }

  async load(): Promise<void> {
    if (!this.session.signedIn()) {
      return;
    }
    try {
      const [page, read] = await Promise.all([
        this.api.invoke(listMyOrders, { limit: 20 }),
        this.api.invoke(listReadNotices),
      ]);
      this.read.set(new Set(read.keys));
      this.all.set(
        page.orders
          .flatMap(noticesOf)
          .sort((a, b) => Date.parse(b.at ?? '') - Date.parse(a.at ?? '') || 0),
      );
      this.failed.set(false);
    } catch {
      this.failed.set(true);
    }
  }

  /** Marks these as read at once; they turn unread again if the server could not keep it. */
  async markRead(notices: readonly Notice[]): Promise<void> {
    const keys = notices.map((n) => n.key).filter((key) => !this.read().has(key));
    if (!keys.length) {
      return;
    }
    const before = this.read();
    this.read.set(new Set([...before, ...keys]));
    try {
      await this.api.invoke(markNoticesRead, { body: { keys: keys.slice(0, 100) } });
    } catch {
      this.read.set(before);
    }
  }
}
