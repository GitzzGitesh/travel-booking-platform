import { DatePipe, formatDate } from '@angular/common';
import { ChangeDetectionStrategy, Component, LOCALE_ID, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  Api,
  listOrdersOutboxDeadLetters,
  listPaymentsOutboxDeadLetters,
  replayOrdersOutboxDeadLetter,
  replayPaymentsOutboxDeadLetter,
} from '@travel-booking/admin-api-client';
import type { OutboxDeadLetter } from '@travel-booking/admin-api-client';
import { describeProblem, problemExtension, problemType } from '../shared/problems';
import { ReasonForm } from '../shared/reason-form';
import { StaffSession } from '../staff-session';

/** Each module keeps its own outbox (ADR 0040): staff read and replay one module's at a time. */
export const outboxes = [
  { module: 'orders', label: 'Orders' },
  { module: 'payments', label: 'Payments' },
] as const;

type OutboxModule = (typeof outboxes)[number]['module'];

/**
 * Messages the outbox gave up delivering after its attempts (ADR 0040): their type, when they failed and why, never their
 * content. A replay (outbox.replay, with a ticket reference) delivers one again; the server audits it and replays it
 * once, and every handler ignores a message it already consumed.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, ReasonForm, RouterLink],
  selector: 'adm-outbox-dead-letters',
  template: `
    <h1>Undelivered messages</h1>
    <p>
      Messages the system gave up delivering after repeated failures. Replay one after the cause is
      fixed; it is delivered once, and a message already handled changes nothing.
    </p>
    <div class="segmented outbox-tabs" role="group" aria-label="Module">
      @for (outbox of outboxes; track outbox.module) {
        <button
          type="button"
          [attr.aria-pressed]="outbox.module === module()"
          (click)="select(outbox.module)"
        >
          {{ outbox.label }}
        </button>
      }
    </div>

    @if (message(); as message) {
      <p
        class="alert"
        [class.alert-error]="message.error"
        [class.alert-info]="!message.error"
        role="status"
      >
        {{ message.text }}
      </p>
    }
    @if (error()) {
      <p class="alert alert-error" role="alert">The list could not be loaded. Try again shortly.</p>
    }

    <div class="table-scroll">
      <table>
        <caption>
          {{
            caption()
          }}
        </caption>
        <thead>
          <tr>
            <th scope="col">Type</th>
            <th scope="col">Occurred (UTC)</th>
            <th scope="col">Given up (UTC)</th>
            <th scope="col">Attempts</th>
            <th scope="col">Last error</th>
            <th scope="col">Order</th>
            @if (canReplay) {
              <th scope="col"><span class="visually-hidden">Action</span></th>
            }
          </tr>
        </thead>
        <tbody>
          @for (letter of letters(); track letter.messageId) {
            <tr>
              <td class="mono">{{ letter.type }}</td>
              <td>{{ letter.occurredAt | date: 'yyyy-MM-dd HH:mm' : 'UTC' }}</td>
              <td>{{ letter.failedAt | date: 'yyyy-MM-dd HH:mm' : 'UTC' }}</td>
              <td>{{ letter.attempts }}</td>
              <td>{{ letter.lastError ?? '—' }}</td>
              <td class="mono">
                @if (letter.orderId && canReadOrders) {
                  <a [routerLink]="['/orders', letter.orderId]">{{ letter.orderId }}</a>
                } @else {
                  {{ letter.orderId ?? '—' }}
                }
              </td>
              @if (canReplay) {
                <td>
                  <button
                    class="btn btn-outline btn-sm"
                    type="button"
                    [attr.aria-pressed]="selected()?.messageId === letter.messageId"
                    [disabled]="busy()"
                    (click)="selected.set(letter)"
                  >
                    Replay…
                  </button>
                </td>
              }
            </tr>
          } @empty {
            @if (!loading()) {
              <tr>
                <td [attr.colspan]="canReplay ? 7 : 6">No undelivered messages.</td>
              </tr>
            }
          }
        </tbody>
      </table>
    </div>
    @if (loading()) {
      <p role="status">Loading…</p>
    } @else if (nextCursor()) {
      <button class="btn btn-outline" type="button" (click)="loadMore()">Load more</button>
    }

    @if (canReplay && selected(); as letter) {
      <section class="action" aria-labelledby="replay-heading">
        <h2 id="replay-heading">Replay a message</h2>
        <p>
          <span class="mono">{{ letter.type }}</span> (message
          <span class="mono">{{ letter.messageId }}</span>), given up after
          {{ letter.attempts }} attempts.
        </p>
        <adm-reason-form
          action="Replay message"
          primary
          [busy]="busy()"
          (submitted)="replay(letter, $event)"
        />
      </section>
    }
  `,
  styles: `
    .outbox-tabs {
      margin-block-end: var(--space-4);
    }
  `,
})
export class OutboxDeadLetters {
  private readonly api = inject(Api);
  private readonly session = inject(StaffSession);
  private readonly locale = inject(LOCALE_ID);

  protected readonly outboxes = outboxes;
  protected readonly canReplay = this.session.can('outbox.replay');
  protected readonly canReadOrders = this.session.can('orders.read');
  protected readonly module = signal<OutboxModule>('orders');
  protected readonly letters = signal<OutboxDeadLetter[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly error = signal(false);
  protected readonly busy = signal(false);
  protected readonly selected = signal<OutboxDeadLetter | null>(null);
  protected readonly message = signal<{ text: string; error: boolean } | null>(null);

  constructor() {
    void this.load();
  }

  protected caption(): string {
    return `${outboxes.find((o) => o.module === this.module())!.label}: messages given up`;
  }

  protected select(module: OutboxModule): void {
    if (module !== this.module()) {
      this.module.set(module);
      this.message.set(null);
      this.reset();
      void this.load();
    }
  }

  protected loadMore(): void {
    void this.load(this.nextCursor() ?? undefined);
  }

  protected async replay(letter: OutboxDeadLetter, reason: string): Promise<void> {
    if (this.busy()) {
      return;
    }
    this.busy.set(true);
    const params = { messageId: letter.messageId, body: { reason } };
    try {
      const result =
        this.module() === 'orders'
          ? await this.api.invoke(replayOrdersOutboxDeadLetter, params)
          : await this.api.invoke(replayPaymentsOutboxDeadLetter, params);
      this.message.set({
        text: `Replayed: ${result.type} is delivered again from ${formatDate(result.nextAttemptAt, 'yyyy-MM-dd HH:mm', this.locale, 'UTC')} UTC.`,
        error: false,
      });
    } catch (error) {
      this.message.set({
        error: true,
        text:
          problemType(error) === 'not-dead-lettered'
            ? `This message is no longer given up on (now ${problemExtension(error, 'state') ?? 'changed'}): it was replayed or delivered already.`
            : describeProblem(error, {
                'outbox-message-not-found': 'This message was not found.',
              }),
      });
    } finally {
      this.busy.set(false);
    }
    // Read the list again: a replayed message leaves it.
    this.reset();
    await this.load();
  }

  private reset(): void {
    this.letters.set([]);
    this.nextCursor.set(null);
    this.selected.set(null);
  }

  private async load(cursor?: string): Promise<void> {
    const module = this.module();
    this.loading.set(true);
    this.error.set(false);
    try {
      const page =
        module === 'orders'
          ? await this.api.invoke(listOrdersOutboxDeadLetters, { cursor })
          : await this.api.invoke(listPaymentsOutboxDeadLetters, { cursor });
      if (module === this.module()) {
        this.letters.update((letters) => [...letters, ...page.messages]);
        this.nextCursor.set(page.nextCursor);
      }
    } catch {
      this.error.set(true);
    } finally {
      this.loading.set(false);
    }
  }
}
