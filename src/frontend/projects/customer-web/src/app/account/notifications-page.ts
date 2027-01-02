import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { instantDate } from '../flights/flight-format';
import { EmptyScene } from '../ui/empty-scene';
import { Icon } from '../ui/icon';
import { AccountShell } from './account-shell';
import { Notices, type Notice, type NoticeKind } from './notices';

type Filter = 'all' | NoticeKind;

/** The notification centre (ADR 0062): what happened to the customer's bookings, newest first, read or not. */
@Component({
  selector: 'app-notifications-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AccountShell, EmptyScene, Icon, RouterLink],
  template: `
    <app-account-shell
      heading="Notifications"
      invitation="Sign in to see news about your trips."
      [state]="state()"
      (retry)="notices.load()"
    >
      <div class="bar">
        <div class="filters" role="group" aria-label="Show">
          @for (option of filters; track option.value) {
            <button
              type="button"
              [attr.aria-pressed]="filter() === option.value"
              (click)="filter.set(option.value)"
            >
              {{ option.label }}
            </button>
          }
        </div>
        <button
          type="button"
          class="btn btn-ghost btn-sm"
          [disabled]="!notices.unread()"
          (click)="notices.markRead(notices.list() ?? [])"
        >
          Mark all as read
        </button>
      </div>
      <p class="visually-hidden" role="status">{{ notices.unread() }} unread</p>
      @if (shown().length) {
        <ul class="card">
          @for (notice of shown(); track notice.key) {
            <li [class.unread]="!notices.isRead(notice)">
              <span class="tile-icon"><app-icon [name]="notice.icon" /></span>
              <div>
                <a
                  [routerLink]="['/booking', notice.orderId]"
                  (click)="notices.markRead([notice])"
                  >{{ notice.title }}</a
                >
                @if (!notices.isRead(notice)) {
                  <span class="badge badge-attention">New</span>
                }
                <p>{{ notice.text }}</p>
                @if (notice.at) {
                  <small>{{ instantDate(notice.at) }}</small>
                }
              </div>
              @if (!notices.isRead(notice)) {
                <button
                  type="button"
                  class="btn btn-ghost btn-sm"
                  (click)="notices.markRead([notice])"
                >
                  Mark as read<span class="visually-hidden">: {{ notice.title }}</span>
                </button>
              }
            </li>
          }
        </ul>
      } @else {
        <div class="card empty-state arrive">
          <app-empty-scene />
          <p class="quote">{{ nothing() }}</p>
        </div>
      }
      <p class="note">
        Choose which emails you get in
        <a routerLink="/account" fragment="email">your email preferences</a>.
      </p>
    </app-account-shell>
  `,
  styles: `
    .bar {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-2);
    }
    .filters {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-2);
    }
    .filters button {
      min-height: 40px;
      padding-inline: var(--space-4);
      border: 1px solid var(--color-line-strong);
      border-radius: 20px;
      background: var(--color-surface);
      color: var(--color-ink);
      font-weight: 600;
      cursor: pointer;
    }
    .filters [aria-pressed='true'] {
      border-color: var(--color-brand);
      background: var(--color-brand-soft);
      color: var(--color-accent-text);
    }
    ul {
      margin: 0;
      padding: 0;
      list-style: none;
      overflow: hidden;
    }
    li {
      display: grid;
      grid-template-columns: auto minmax(0, 1fr) auto;
      align-items: start;
      gap: var(--space-3);
      padding: var(--space-4) var(--space-5);
    }
    li + li {
      border-block-start: 1px solid var(--color-hairline);
    }
    .unread {
      background: #fff8f3;
    }
    li a {
      color: var(--color-ink);
      font-weight: 700;
      text-decoration: none;
    }
    li a:hover {
      text-decoration: underline;
    }
    .badge {
      margin-inline-start: var(--space-2);
    }
    small,
    .note {
      color: var(--color-muted);
      font-size: var(--text-footnote);
    }
    @media (max-width: 599.98px) {
      li {
        grid-template-columns: auto minmax(0, 1fr);
      }
      li > button {
        grid-column: 2;
        justify-self: start;
        padding-inline: 0;
      }
    }
  `,
})
export class NotificationsPage {
  protected readonly notices = inject(Notices);
  protected readonly instantDate = instantDate;

  protected readonly filters: readonly { value: Filter; label: string }[] = [
    { value: 'all', label: 'All' },
    { value: 'booking', label: 'Bookings' },
    { value: 'refund', label: 'Refunds' },
    { value: 'schedule', label: 'Schedule changes' },
    { value: 'offer', label: 'Offers' },
  ];
  protected readonly filter = signal<Filter>('all');
  protected readonly state = computed(() =>
    this.notices.failed() ? 'error' : this.notices.list() ? 'ready' : 'loading',
  );
  protected readonly shown = computed<readonly Notice[]>(() =>
    (this.notices.list() ?? []).filter(
      (notice) => this.filter() === 'all' || notice.kind === this.filter(),
    ),
  );
  // Never a promise the product does not keep: airline schedule changes do not reach us yet.
  protected readonly nothing = computed(() => {
    switch (this.filter()) {
      case 'schedule':
        return 'Airline schedule changes are not shown here yet. Check your flight times with the airline before you travel.';
      case 'offer':
        return 'No offers right now.';
      case 'refund':
        return 'No refunds.';
      default:
        return 'Nothing new. News about your bookings comes here.';
    }
  });
}
