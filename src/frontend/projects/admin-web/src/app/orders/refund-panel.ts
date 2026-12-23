import { DatePipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import {
  Api,
  decideRefundCase,
  listOrderRefundCases,
  openRefundCase,
  quoteRefund,
  stateSupplierRefund,
  withdrawRefundCase,
} from '@travel-booking/admin-api-client';
import type {
  AdminOrderItem,
  RefundCaseKind,
  RefundCaseRequest,
  RefundCaseResponse,
  RefundQuoteResponse,
} from '@travel-booking/admin-api-client';
import { describeProblem, problemType } from '../shared/problems';
import { ReasonForm, reasonPattern } from '../shared/reason-form';
import { StaffSession } from '../staff-session';
import { MoneyPipe } from '../shared/money';
import { StatusBadge } from '../shared/status';

/** The server's format for amounts (RefundCaseRequest): digits, with up to four decimals. */
export const amountPattern = /^\d{1,13}(\.\d{1,4})?$/;

const refundProblems: Record<string, string> = {
  'not-found': 'This order or refund case was not found.',
  'idempotency-conflict':
    'This request was already sent with other details. Check it and send it again.',
  'not-captured': 'Nothing was charged for this order: there is nothing to refund.',
  'item-not-cancellable': 'Only confirmed items of this order can be cancelled.',
  'exceeds-refundable': 'The amount exceeds what can still be refunded for this order.',
  'self-approval-not-allowed': 'Nobody approves their own refund.',
  'withdrawal-requester-only': 'Only the person who opened the case can withdraw it.',
  'already-decided': 'This case was already decided.',
  'request-expired': 'This case waited too long to be approved: reject it and open a new one.',
  'staff-account-required': 'A staff account is required.',
  'quote-unavailable': 'The supplier could not be asked just now. Try again shortly.',
  'refund-awaiting-supplier':
    "This case waits for the supplier's answer: it is decided once the refund is known.",
  'capture-in-progress': 'The charge is still being taken. Try again in a few minutes.',
  'supplier-refund-not-accepted':
    "A flight's refund comes from its supplier. Type it only after the supplier refused to cancel.",
  'refund-not-awaiting-statement': "This case no longer waits for the supplier's refund.",
};

/**
 * Cancellations and refunds of an order (ADR 0027, ADR 0037). A flight is cancelled through its supplier by the server,
 * which computes the refund from what the supplier states. A hotel, or a flight whose supplier refused, is recorded as
 * cancelled at the supplier's desk with the supplier's refund. Staff can also propose a goodwill amount. In every case
 * a different person approves.
 * Opening a case carries an idempotency key kept until the server answers, so a retry after a lost answer never opens
 * a second case. The server enforces every rule; this panel only offers what the permissions allow.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, MoneyPipe, ReasonForm, StatusBadge],
  selector: 'adm-refund-panel',
  template: `
    <section class="action" aria-labelledby="refunds">
      <h2 id="refunds">Cancellations and refunds</h2>
      @if (state() === 'error') {
        <p class="alert alert-error" role="alert">The refund cases could not be loaded.</p>
      }
      @if (cases().length > 0) {
        <div class="table-scroll">
          <table>
            <thead>
              <tr>
                <th scope="col">Opened (UTC)</th>
                <th scope="col">Kind</th>
                <th scope="col">Refund</th>
                <th scope="col">Status</th>
                <th scope="col">Opened by</th>
                <th scope="col">Reference</th>
              </tr>
            </thead>
            <tbody>
              @for (refundCase of cases(); track refundCase.caseId) {
                <tr>
                  <td>{{ refundCase.requestedAt | date: 'yyyy-MM-dd HH:mm' : 'UTC' }}</td>
                  <td>
                    {{ refundCase.kind }}
                    @if (refundCase.supplierReference) {
                      (<span class="mono">{{ refundCase.supplierReference }}</span
                      >)
                    }
                  </td>
                  <td>
                    {{ refundCase.amount | money }}
                    @if (refundCase.fee !== '0') {
                      (fee
                      {{
                        { amount: refundCase.fee, currency: refundCase.amount.currency } | money
                      }})
                    }
                  </td>
                  <td><adm-status [value]="refundCase.status" /></td>
                  <td class="mono">{{ refundCase.requestedBy }}</td>
                  <td>{{ refundCase.reason }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      } @else if (state() === 'loaded') {
        <p>No refund cases.</p>
      }

      @for (refundCase of pending(); track refundCase.caseId) {
        <h3>
          {{ refundCase.kind }} refund of {{ refundCase.amount | money }} waiting for approval
        </h3>
        @if (session.can('refunds.approve')) {
          <adm-reason-form
            label="Ticket reference to approve the refund"
            action="Approve refund"
            primary
            [busy]="busy()"
            (submitted)="decide(refundCase.caseId, true, $event)"
          />
          <adm-reason-form
            label="Ticket reference to reject the refund"
            action="Reject refund"
            [busy]="busy()"
            (submitted)="decide(refundCase.caseId, false, $event)"
          />
        }
        @if (session.can('refunds.request')) {
          <adm-reason-form
            label="Ticket reference to withdraw your case"
            action="Withdraw case"
            [busy]="busy()"
            (submitted)="withdraw(refundCase.caseId, $event)"
          />
        }
      }

      @for (refundCase of awaiting(); track refundCase.caseId) {
        <h3>Cancellation waiting for the supplier</h3>
        @if (stateable(refundCase)) {
          <p>
            The supplier cancelled the booking but has not stated its refund. Once it does, record
            it here.
          </p>
        } @else {
          <p>
            The supplier's answer is awaited. The server looks the booking up by itself; nothing
            needs doing yet.
          </p>
        }
        @if (session.can('refunds.request') && stateable(refundCase)) {
          <form class="open-form" (submit)="recordStatement(refundCase.caseId, $event)" novalidate>
            <label [for]="'stated-refund-' + refundCase.caseId">Refund the supplier states</label>
            <input
              [id]="'stated-refund-' + refundCase.caseId"
              name="statedRefund"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              maxlength="18"
              [disabled]="busy()"
              [value]="statedRefund()"
              (input)="editStatement(statedRefund, $any($event.target).value)"
            />
            <label [for]="'stated-reference-' + refundCase.caseId"
              >Supplier's reference for its statement</label
            >
            <input
              [id]="'stated-reference-' + refundCase.caseId"
              name="statedReference"
              type="text"
              autocomplete="off"
              maxlength="200"
              [disabled]="busy()"
              [value]="statedReference()"
              (input)="editStatement(statedReference, $any($event.target).value)"
            />
            <label [for]="'stated-reason-' + refundCase.caseId">Ticket reference</label>
            <input
              [id]="'stated-reason-' + refundCase.caseId"
              name="statedReason"
              type="text"
              autocomplete="off"
              maxlength="200"
              [disabled]="busy()"
              [value]="statedReason()"
              (input)="editStatement(statedReason, $any($event.target).value)"
            />
            <span class="hint">Whoever records it cannot approve the refund.</span>
            <button class="btn btn-primary" type="submit" [disabled]="busy()">
              Record the supplier's refund
            </button>
          </form>
        }
      }

      @if (session.can('refunds.request')) {
        <h3>Open a case</h3>
        <form class="open-form" (submit)="open($event)" novalidate>
          <fieldset>
            <legend>Kind</legend>
            <label>
              <input
                type="radio"
                name="refund-kind"
                [checked]="kind() === 'Cancellation'"
                [disabled]="busy()"
                (change)="choose('Cancellation')"
              />
              Cancellation
            </label>
            <label>
              <input
                type="radio"
                name="refund-kind"
                [checked]="kind() === 'Goodwill'"
                [disabled]="busy()"
                (change)="choose('Goodwill')"
              />
              Goodwill refund
            </label>
          </fieldset>

          @if (kind() === 'Cancellation') {
            <fieldset>
              <legend>Items to cancel</legend>
              @for (item of confirmed(); track item.itemId) {
                <label>
                  <input
                    type="checkbox"
                    [checked]="itemIds().includes(item.itemId)"
                    [disabled]="busy()"
                    (change)="toggle(item.itemId, $any($event.target).checked)"
                  />
                  {{ item.product ?? 'Flight' }} <span class="mono">{{ item.itemId }}</span> ({{
                    item.agreedPrice | money
                  }})
                  @if (item.supplierCancellationRefused) {
                    (the supplier refused to cancel)
                  }
                </label>
                <button
                  class="btn"
                  type="button"
                  [disabled]="busy()"
                  (click)="getQuote(item.itemId)"
                >
                  Get the refund quote
                </button>
                @if (quote(); as quote) {
                  @if (quote.itemId === item.itemId) {
                    <p class="quote" role="status">{{ describeQuote(quote) }}</p>
                  }
                }
              } @empty {
                <p>No confirmed items: nothing can be cancelled.</p>
              }
            </fieldset>
          }
          @if (kind() === 'Cancellation' && !desk()) {
            <span class="hint"
              >The server asks the supplier to cancel and computes the refund from what the supplier
              states. A second person then approves it.</span
            >
          } @else if (kind() === 'Cancellation') {
            <label for="supplier-reference">Supplier's cancellation reference</label>
            <input
              id="supplier-reference"
              name="supplierReference"
              type="text"
              autocomplete="off"
              maxlength="200"
              [disabled]="busy()"
              [value]="supplierReference()"
              (input)="edit(supplierReference, $any($event.target).value)"
            />
            <label for="supplier-refund">Refund the supplier gives back for these items</label>
            <input
              id="supplier-refund"
              name="supplierRefund"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              maxlength="18"
              [disabled]="busy()"
              [value]="supplierRefund()"
              (input)="edit(supplierRefund, $any($event.target).value)"
            />
            <span class="hint"
              >The server computes the customer's refund from it (never more than was paid for these
              items, less any disclosed fee).</span
            >
          } @else if (kind() === 'Goodwill') {
            <label for="goodwill-amount">Amount to refund</label>
            <input
              id="goodwill-amount"
              name="amount"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              maxlength="18"
              [disabled]="busy()"
              [value]="amount()"
              (input)="edit(amount, $any($event.target).value)"
            />
          }

          <label for="refund-reason">Ticket reference</label>
          <input
            id="refund-reason"
            name="reason"
            type="text"
            autocomplete="off"
            maxlength="200"
            [disabled]="busy()"
            [value]="reason()"
            (input)="edit(reason, $any($event.target).value)"
          />
          <span class="hint">A ticket or case reference: never personal data or card numbers.</span>
          @if (invalid(); as invalid) {
            <p class="alert alert-error" role="alert">{{ invalid }}</p>
          }
          <button class="btn btn-primary" type="submit" [disabled]="busy() || !kind()">
            Open case
          </button>
        </form>
      }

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
    </section>
  `,
  styles: `
    .open-form {
      display: grid;
      gap: var(--space-2);
      max-width: 40rem;
    }
    .open-form fieldset label {
      display: block;
    }
    .hint {
      font-size: var(--text-sm);
    }
    .quote {
      margin: 0;
    }
  `,
})
export class RefundPanel {
  private readonly api = inject(Api);
  protected readonly session = inject(StaffSession);

  readonly orderId = input.required<string>();
  readonly items = input.required<AdminOrderItem[]>();
  /** A case was opened or decided: the order (items, timeline) changed. */
  readonly changed = output<void>();

  protected readonly cases = signal<RefundCaseResponse[]>([]);
  protected readonly pending = computed(() =>
    this.cases().filter((c) => c.status === 'PendingApproval'),
  );
  protected readonly awaiting = computed(() =>
    this.cases().filter((c) => c.status === 'AwaitingSupplier'),
  );
  /** A refund is recorded only once the supplier has cancelled (the item is Cancelled), never while its answer is awaited. */
  protected stateable(refundCase: RefundCaseResponse): boolean {
    return this.items().some(
      (item) => refundCase.itemIds.includes(item.itemId) && item.status === 'Cancelled',
    );
  }
  protected readonly confirmed = computed(() =>
    this.items().filter((item) => item.status === 'Confirmed' || item.status === 'Fulfilled'),
  );
  /** A desk record (supplier's reference and refund typed in): hotels, and flights whose supplier refused. */
  protected readonly desk = computed(() => {
    const chosen = this.items().filter((item) => this.itemIds().includes(item.itemId));
    return (
      chosen.length > 0 &&
      chosen.every((item) => item.product === 'Hotel' || item.supplierCancellationRefused)
    );
  });
  protected readonly quote = signal<RefundQuoteResponse | null>(null);
  protected readonly statedRefund = signal('');
  protected readonly statedReference = signal('');
  protected readonly statedReason = signal('');
  protected readonly state = signal<'loading' | 'loaded' | 'error'>('loading');
  protected readonly busy = signal(false);
  protected readonly message = signal<{ text: string; error: boolean } | null>(null);

  protected readonly kind = signal<RefundCaseKind>(null);
  protected readonly itemIds = signal<string[]>([]);
  protected readonly supplierReference = signal('');
  protected readonly supplierRefund = signal('');
  protected readonly amount = signal('');
  protected readonly reason = signal('');
  protected readonly invalid = signal<string | null>(null);

  // Kept until the server answers; a changed request gets a new key, so a replay never carries other details.
  private idempotencyKey: string | null = null;
  private statementKey: string | null = null;

  constructor() {
    effect(() => void this.load(this.orderId()));
  }

  protected choose(kind: RefundCaseKind): void {
    this.kind.set(kind);
    this.idempotencyKey = null;
  }

  protected toggle(itemId: string, checked: boolean): void {
    this.itemIds.update((ids) => (checked ? [...ids, itemId] : ids.filter((id) => id !== itemId)));
    this.idempotencyKey = null;
  }

  protected edit(field: { set(value: string): void }, value: string): void {
    field.set(value);
    this.idempotencyKey = null;
  }

  protected async open(event: Event): Promise<void> {
    event.preventDefault();
    const request = this.request();
    this.invalid.set(typeof request === 'string' ? request : null);
    if (typeof request === 'string' || this.busy()) {
      return;
    }
    this.idempotencyKey ??= crypto.randomUUID();
    const key = this.idempotencyKey;
    await this.act(async () => {
      const opened = await this.api.invoke(openRefundCase, {
        orderId: this.orderId(),
        'Idempotency-Key': key,
        body: request,
      });
      this.reset();
      switch (opened.status) {
        case 'AwaitingSupplier':
          return "Sent to the supplier: the case waits for the supplier's answer or refund, then for approval.";
        case 'NoRefund':
          return 'Cancelled: nothing is refunded.';
        case 'Rejected':
          return 'The supplier refused to cancel: the booking stands. You can record a cancellation agreed at its desk.';
        default:
          return `Case opened: a refund of ${opened.amount.amount} ${opened.amount.currency} waits for a different person's approval.`;
      }
    });
  }

  protected async getQuote(itemId: string): Promise<void> {
    if (this.busy()) {
      return;
    }
    this.busy.set(true);
    this.quote.set(null);
    try {
      this.quote.set(await this.api.invoke(quoteRefund, { orderId: this.orderId(), itemId }));
    } catch (error) {
      this.message.set({ text: describeProblem(error, refundProblems), error: true });
    } finally {
      this.busy.set(false);
    }
  }

  protected describeQuote(quote: RefundQuoteResponse): string {
    if (quote.neverCharged) {
      return 'Nothing was charged: cancelling refunds nothing and releases the hold.';
    }
    if (!quote.refund) {
      return 'The supplier states no refund yet: it is recorded once the supplier states it.';
    }
    const refund = `${quote.refund.amount} ${quote.refund.currency}`;
    const fee = quote.fee !== '0' ? `, after a fee of ${quote.fee}` : '';
    const how = quote.kind ? ` (${quote.kind})` : '';
    return `Refund if cancelled now: ${quote.atLeast ? 'at least ' : ''}${refund}${fee}${how}. Nothing is changed by asking.`;
  }

  protected editStatement(field: { set(value: string): void }, value: string): void {
    field.set(value);
    this.statementKey = null;
  }

  protected async recordStatement(caseId: string, event: Event): Promise<void> {
    event.preventDefault();
    const supplierRefund = this.statedRefund().trim();
    const supplierReference = this.statedReference().trim();
    const reason = this.statedReason().trim();
    const invalid = !amountPattern.test(supplierRefund)
      ? "Give the supplier's refund, such as 0, 120 or 120.50."
      : !reasonPattern.test(supplierReference)
        ? "Give the supplier's reference for its statement."
        : !reasonPattern.test(reason)
          ? 'Give a ticket reference: 3 to 200 letters, digits, spaces or . _ : / # -.'
          : null;
    this.invalid.set(invalid);
    if (invalid || this.busy()) {
      return;
    }
    this.statementKey ??= crypto.randomUUID();
    const key = this.statementKey;
    await this.act(async () => {
      const stated = await this.api.invoke(stateSupplierRefund, {
        caseId,
        'Idempotency-Key': key,
        body: { supplierRefund, supplierReference, reason },
      });
      this.statedRefund.set('');
      this.statedReference.set('');
      this.statedReason.set('');
      this.statementKey = null;
      return stated.status === 'NoRefund'
        ? 'Recorded: the supplier refunds nothing, so nothing is refunded.'
        : `Recorded: a refund of ${stated.amount.amount} ${stated.amount.currency} waits for a different person's approval.`;
    });
  }

  protected decide(caseId: string, approve: boolean, reason: string): Promise<void> {
    return this.act(async () => {
      await this.api.invoke(decideRefundCase, { caseId, body: { approve, reason } });
      return approve
        ? 'Refund approved: it is sent to the payment provider once.'
        : 'Refund rejected: nothing is refunded.';
    });
  }

  protected withdraw(caseId: string, reason: string): Promise<void> {
    return this.act(async () => {
      await this.api.invoke(withdrawRefundCase, { caseId, body: { reason } });
      return 'Case withdrawn: nothing is refunded.';
    });
  }

  // The same checks as the server (which checks again), so a mistake is shown before anything is sent.
  private request(): RefundCaseRequest | string {
    const reason = this.reason().trim();
    if (!reasonPattern.test(reason)) {
      return 'Give a ticket reference: 3 to 200 letters, digits, spaces or . _ : / # -.';
    }
    if (this.kind() === 'Goodwill') {
      const amount = this.amount().trim();
      return amountPattern.test(amount) && Number(amount) > 0
        ? { kind: 'Goodwill', amount, reason }
        : 'Give an amount above zero, such as 25 or 25.50.';
    }
    if (this.itemIds().length === 0) {
      return 'Choose the items to cancel.';
    }
    if (!this.desk()) {
      return { kind: 'Cancellation', itemIds: this.itemIds(), reason };
    }
    const supplierReference = this.supplierReference().trim();
    const supplierRefund = this.supplierRefund().trim();
    if (!reasonPattern.test(supplierReference)) {
      return "Give the supplier's cancellation reference.";
    }
    if (!amountPattern.test(supplierRefund)) {
      return "Give the supplier's refund, such as 0, 120 or 120.50.";
    }
    return {
      kind: 'Cancellation',
      itemIds: this.itemIds(),
      supplierReference,
      supplierRefund,
      reason,
    };
  }

  private reset(): void {
    this.kind.set(null);
    this.itemIds.set([]);
    this.supplierReference.set('');
    this.supplierRefund.set('');
    this.amount.set('');
    this.reason.set('');
    this.quote.set(null);
    this.idempotencyKey = null;
  }

  private async act(action: () => Promise<string>): Promise<void> {
    if (this.busy()) {
      return;
    }
    this.busy.set(true);
    try {
      this.message.set({ text: await action(), error: false });
      await this.load(this.orderId(), false);
      this.changed.emit();
    } catch (error) {
      if (problemType(error) === 'idempotency-conflict') {
        this.idempotencyKey = null; // "start again" sends a new request
        this.statementKey = null;
      }
      this.message.set({ text: describeProblem(error, refundProblems), error: true });
    } finally {
      this.busy.set(false);
    }
  }

  private async load(orderId: string, reset = true): Promise<void> {
    if (reset) {
      this.message.set(null);
    }
    try {
      this.cases.set(await this.api.invoke(listOrderRefundCases, { orderId }));
      this.state.set('loaded');
    } catch {
      this.state.set('error');
    }
  }
}
