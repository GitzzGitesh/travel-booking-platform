import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import {
  Api,
  decidePromoCode,
  getPromoCode,
  listPromoCodes,
  proposePromoCode,
  retirePromoCode,
  withdrawPromoCode,
} from '@travel-booking/admin-api-client';
import type {
  PromoCodeDetail,
  PromoCodeProposalRequest,
  PromoCodeResponse,
} from '@travel-booking/admin-api-client';
import { MoneyPipe } from '../shared/money';
import { describeProblem, problemType } from '../shared/problems';
import { ReasonForm, reasonPattern } from '../shared/reason-form';
import { StaffSession } from '../staff-session';
import { percentPattern, pricingAmountPattern } from './pricing-rules';

/** The server's formats and limits (PromoCodeProposalRequest, PromoTerms); it checks again. */
const promoCodePattern = /^[A-Z0-9-]{4,20}$/;
const currencyPattern = /^[A-Z]{3}$/;
const maxUsesLimit = 1_000_000;

const statuses = ['Proposed', 'Active', 'Rejected', 'Withdrawn', 'Lapsed', 'Retired'] as const;

const promoProblems: Record<string, string> = {
  'not-found': 'This promo code was not found. Reload the page.',
  'idempotency-conflict':
    'This proposal was already sent with other details. Check it and send it again.',
  'promo-code-exists':
    'This code is already proposed or active. Retire or withdraw it first, or choose another.',
  'already-decided': 'This promo code was already decided, withdrawn or retired.',
  'request-expired': 'This promo code waited too long to be approved: propose it again.',
  'self-approval-not-allowed': 'Nobody approves or rejects their own promo code.',
  'withdrawal-only': 'Only the person who proposed a promo code can withdraw it.',
  'staff-account-required': 'A staff account is required.',
  'invalid-request':
    'The server refused this: check the amounts (no more decimals than the currency has), the dates, the limits and the ticket reference.',
};

/**
 * Promo codes (ADR 0054), with maker-checker: one person proposes a code with its terms and a ticket reference; a
 * different person approves or rejects it. The terms never change afterwards: a wrong code is retired and another one is
 * proposed. Retiring stops new uses at once and needs one person. The server enforces every rule; this page only offers
 * what the permissions allow.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, ReasonForm],
  selector: 'adm-promo-codes',
  template: `
    <h1>Promo codes</h1>
    <p>
      A customer applies one code to an unpaid booking. The discount comes off the total they pay
      us, never off what they pay at the hotel. An order holds one use, given back if it is not
      booked.
    </p>
    @if (message(); as message) {
      <p
        class="alert"
        [class.alert-error]="message.error"
        [class.alert-success]="!message.error"
        [attr.role]="message.error ? 'alert' : 'status'"
      >
        {{ message.text }}
      </p>
    }

    @if (session.can('pricing.propose')) {
      @if (drafting()) {
        <section aria-labelledby="proposal">
          <h2 id="proposal">Propose a promo code</h2>
          <form class="propose-form" (submit)="propose($event)" novalidate>
            <label for="promo-code">Code</label>
            <input
              id="promo-code"
              name="code"
              type="text"
              autocomplete="off"
              maxlength="20"
              aria-describedby="promo-code-hint"
              [disabled]="busy()"
              [value]="code()"
              (input)="edit(code, $any($event.target).value)"
            />
            <span class="hint" id="promo-code-hint">4 to 20 letters, digits or hyphens.</span>
            <label for="promo-product">Valid for</label>
            <select
              id="promo-product"
              name="product"
              [disabled]="busy()"
              (input)="edit(product, $any($event.target).value)"
            >
              <option value="Any" [selected]="product() === 'Any'">Flights and hotels</option>
              <option value="Flight" [selected]="product() === 'Flight'">Flights</option>
              <option value="Hotel" [selected]="product() === 'Hotel'">Hotels</option>
            </select>
            <label for="promo-currency">Currency (ISO code, such as TND)</label>
            <input
              id="promo-currency"
              name="currency"
              type="text"
              autocomplete="off"
              maxlength="3"
              [disabled]="busy()"
              [value]="currency()"
              (input)="edit(currency, $any($event.target).value)"
            />
            <label for="promo-kind">Discount</label>
            <select
              id="promo-kind"
              name="kind"
              [disabled]="busy()"
              (input)="edit(kind, $any($event.target).value)"
            >
              <option value="Percent" [selected]="kind() === 'Percent'">
                Percent of the total
              </option>
              <option value="Fixed" [selected]="kind() === 'Fixed'">Fixed amount</option>
            </select>
            <label for="promo-value">{{
              kind() === 'Percent' ? 'Percent (0.01 to 99.99)' : 'Amount'
            }}</label>
            <input
              id="promo-value"
              name="value"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              maxlength="10"
              [disabled]="busy()"
              [value]="value()"
              (input)="edit(value, $any($event.target).value)"
            />
            @if (kind() === 'Percent') {
              <label for="promo-max-discount">Most it takes off (optional)</label>
              <input
                id="promo-max-discount"
                name="maxDiscount"
                type="text"
                inputmode="decimal"
                autocomplete="off"
                maxlength="10"
                [disabled]="busy()"
                [value]="maxDiscount()"
                (input)="edit(maxDiscount, $any($event.target).value)"
              />
            }
            <label for="promo-minimum">Minimum spend (optional)</label>
            <input
              id="promo-minimum"
              name="minimumSpend"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              maxlength="10"
              [disabled]="busy()"
              [value]="minimumSpend()"
              (input)="edit(minimumSpend, $any($event.target).value)"
            />
            <label for="promo-from">Starts (UTC)</label>
            <input
              id="promo-from"
              name="validFrom"
              type="datetime-local"
              [disabled]="busy()"
              [value]="validFrom()"
              (input)="edit(validFrom, $any($event.target).value)"
            />
            <label for="promo-until">Ends (UTC)</label>
            <input
              id="promo-until"
              name="validUntil"
              type="datetime-local"
              [disabled]="busy()"
              [value]="validUntil()"
              (input)="edit(validUntil, $any($event.target).value)"
            />
            <label for="promo-uses">Uses in total</label>
            <input
              id="promo-uses"
              name="maxUses"
              type="text"
              inputmode="numeric"
              autocomplete="off"
              maxlength="7"
              [disabled]="busy()"
              [value]="maxUses()"
              (input)="edit(maxUses, $any($event.target).value)"
            />
            <label for="promo-uses-customer">Uses per customer</label>
            <input
              id="promo-uses-customer"
              name="maxUsesPerCustomer"
              type="text"
              inputmode="numeric"
              autocomplete="off"
              maxlength="7"
              [disabled]="busy()"
              [value]="maxUsesPerCustomer()"
              (input)="edit(maxUsesPerCustomer, $any($event.target).value)"
            />
            <label class="check" for="promo-listed">
              <input
                id="promo-listed"
                name="listed"
                type="checkbox"
                aria-describedby="promo-listed-hint"
                [disabled]="busy()"
                [checked]="listed()"
                (change)="list($any($event.target).checked)"
              />
              Show this code to customers
            </label>
            <span class="hint" id="promo-listed-hint"
              >Customers see it in the coupon list while they book. Leave it off for a code meant
              for particular people.</span
            >
            <label for="promo-reason">Ticket reference</label>
            <input
              id="promo-reason"
              name="reason"
              type="text"
              autocomplete="off"
              maxlength="200"
              aria-describedby="promo-reason-hint"
              [disabled]="busy()"
              [value]="reason()"
              (input)="edit(reason, $any($event.target).value)"
            />
            <span class="hint" id="promo-reason-hint"
              >A ticket or case reference: never personal data. Whoever proposes cannot
              approve.</span
            >
            @if (invalid(); as invalid) {
              <p class="alert alert-error" role="alert">{{ invalid }}</p>
            }
            <div class="row-actions">
              <button class="btn btn-primary" type="submit" [disabled]="busy()">Propose</button>
              <button class="btn btn-outline" type="button" [disabled]="busy()" (click)="cancel()">
                Cancel
              </button>
            </div>
          </form>
        </section>
      } @else {
        <p>
          <button class="btn btn-primary" type="button" [disabled]="busy()" (click)="start()">
            Propose a promo code
          </button>
        </p>
      }
    }

    <section aria-labelledby="codes">
      <h2 id="codes">Codes</h2>
      <p class="filter">
        <label for="promo-status">Status</label>
        <select
          id="promo-status"
          name="status"
          [disabled]="busy()"
          (input)="filter($any($event.target).value)"
        >
          <option value="" [selected]="status() === ''">All</option>
          @for (option of statuses; track option) {
            <option [value]="option" [selected]="status() === option">{{ option }}</option>
          }
        </select>
      </p>
      @if (state() === 'error') {
        <p class="alert alert-error" role="alert">
          The promo codes could not be loaded. Try again shortly.
        </p>
      }
      <div class="table-scroll">
        <table>
          <thead>
            <tr>
              <th scope="col">Code</th>
              <th scope="col">Status</th>
              <th scope="col">Discount</th>
              <th scope="col">Valid for</th>
              <th scope="col">Ends (UTC)</th>
              <th scope="col">Uses held</th>
              <th scope="col">Details</th>
            </tr>
          </thead>
          <tbody>
            @for (item of codes(); track item.promoCodeId) {
              <tr>
                <td class="mono">{{ item.code }}</td>
                <td>{{ item.status }}</td>
                <td>{{ discountText(item) }}</td>
                <td>{{ productText(item) }}</td>
                <td>{{ item.validUntil | date: 'yyyy-MM-dd HH:mm' : 'UTC' }}</td>
                <td>{{ item.usesHeld }} of {{ item.maxUses }}</td>
                <td>
                  <button
                    class="btn btn-outline"
                    type="button"
                    [disabled]="busy()"
                    [attr.aria-label]="'Open ' + item.code"
                    (click)="open(item.promoCodeId)"
                  >
                    Open
                  </button>
                </td>
              </tr>
            } @empty {
              @if (state() === 'loaded') {
                <tr>
                  <td colspan="7">No promo codes{{ status() ? ' with this status' : ' yet' }}.</td>
                </tr>
              }
            }
          </tbody>
        </table>
      </div>
      @if (state() === 'loading') {
        <p role="status">Loading…</p>
      }
      @if (nextCursor()) {
        <button class="btn btn-outline" type="button" [disabled]="busy()" (click)="more()">
          Show more
        </button>
      }
    </section>

    @if (detail(); as shown) {
      @let item = shown.promoCode;
      <section class="detail" aria-labelledby="promo-detail">
        <h2 id="promo-detail">{{ item.code }}: {{ item.status }}</h2>
        <dl>
          <dt>Discount</dt>
          <dd>{{ discountText(item) }}</dd>
          <dt>Valid for</dt>
          <dd>{{ productText(item) }}</dd>
          <dt>Minimum spend</dt>
          <dd>{{ item.minimumSpend ? amount(item.minimumSpend, item.currency) : 'None' }}</dd>
          <dt>Shown to customers</dt>
          <dd>{{ item.listed ? 'Yes, in the coupon list' : 'No, only to those who know it' }}</dd>
          <dt>Dates</dt>
          <dd>
            {{ item.validFrom | date: 'yyyy-MM-dd HH:mm' : 'UTC' }} to
            {{ item.validUntil | date: 'yyyy-MM-dd HH:mm' : 'UTC' }} UTC
          </dd>
          <dt>Uses</dt>
          <dd>
            {{ item.usesHeld }} of {{ item.maxUses }} held, {{ shown.usesRedeemed }} of them booked;
            {{ item.maxUsesPerCustomer }} per customer
          </dd>
          <dt>Proposed</dt>
          <dd>
            {{ item.proposedAt | date: 'yyyy-MM-dd HH:mm' : 'UTC' }} UTC by
            <span class="mono">{{ item.proposedBy }}</span>
            @if (own(item)) {
              (you)
            }
          </dd>
          <dt>Reference</dt>
          <dd>{{ item.reason }}</dd>
          @if (item.decidedAt) {
            <dt>Decided</dt>
            <dd>
              {{ item.decidedAt | date: 'yyyy-MM-dd HH:mm' : 'UTC' }} UTC by
              <span class="mono">{{ item.decidedBy }}</span>
              @if (shown.decisionReason) {
                ({{ shown.decisionReason }})
              }
            </dd>
          }
          @if (item.retiredAt) {
            <dt>Retired</dt>
            <dd>
              {{ item.retiredAt | date: 'yyyy-MM-dd HH:mm' : 'UTC' }} UTC by
              <span class="mono">{{ item.retiredBy }}</span>
            </dd>
          }
        </dl>
        @if (item.status === 'Proposed' && session.can('pricing.approve') && !own(item)) {
          <adm-reason-form
            label="Ticket reference to approve the code"
            action="Approve code"
            primary
            [busy]="busy()"
            (submitted)="decide(item.promoCodeId, true, $event)"
          />
          <adm-reason-form
            label="Ticket reference to reject the code"
            action="Reject code"
            [busy]="busy()"
            (submitted)="decide(item.promoCodeId, false, $event)"
          />
        }
        @if (item.status === 'Proposed' && session.can('pricing.propose') && own(item)) {
          <p class="hint">A different person approves or rejects your proposal.</p>
          <adm-reason-form
            label="Ticket reference to withdraw your proposal"
            action="Withdraw proposal"
            [busy]="busy()"
            (submitted)="withdraw(item.promoCodeId, $event)"
          />
        }
        @if (item.status === 'Active' && session.can('pricing.propose')) {
          <p class="hint">
            Retiring takes effect at once. Bookings that already hold a use keep their discount.
          </p>
          <adm-reason-form
            label="Ticket reference to retire the code"
            action="Retire code"
            [busy]="busy()"
            (submitted)="retire(item.promoCodeId, $event)"
          />
        }
        <p>
          <button
            class="btn btn-outline"
            type="button"
            [disabled]="busy()"
            (click)="detail.set(null)"
          >
            Close
          </button>
        </p>
      </section>
    }
  `,
  styles: `
    .propose-form {
      display: grid;
      gap: var(--space-2);
      max-width: 40rem;
    }
    .check {
      display: flex;
      align-items: center;
      gap: var(--space-2);
    }
    .hint {
      font-size: var(--text-sm);
    }
    .row-actions,
    .filter {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: var(--space-2);
    }
    .detail {
      display: grid;
      gap: var(--space-2);
    }
    .detail dl {
      display: grid;
      grid-template-columns: max-content minmax(0, 1fr);
      gap: var(--space-1) var(--space-3);
      margin: 0;
    }
    .detail dd {
      margin: 0;
      overflow-wrap: anywhere;
    }
  `,
})
export class PromoCodes {
  private readonly api = inject(Api);
  protected readonly session = inject(StaffSession);
  private readonly money = new MoneyPipe();
  protected readonly statuses = statuses;

  protected readonly codes = signal<PromoCodeResponse[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly status = signal('');
  protected readonly detail = signal<PromoCodeDetail | null>(null);
  protected readonly state = signal<'loading' | 'loaded' | 'error'>('loading');
  protected readonly busy = signal(false);
  protected readonly message = signal<{ text: string; error: boolean } | null>(null);
  protected readonly invalid = signal<string | null>(null);

  protected readonly drafting = signal(false);
  protected readonly code = signal('');
  protected readonly product = signal('Any');
  protected readonly currency = signal('');
  protected readonly kind = signal('Percent');
  protected readonly value = signal('');
  protected readonly maxDiscount = signal('');
  protected readonly minimumSpend = signal('');
  protected readonly validFrom = signal('');
  protected readonly validUntil = signal('');
  protected readonly maxUses = signal('');
  protected readonly maxUsesPerCustomer = signal('1');
  protected readonly listed = signal(false);
  protected readonly reason = signal('');

  // Kept until the server answers; a changed proposal gets a new key, so a replay never carries other details.
  private idempotencyKey: string | null = null;
  // The newest list request: an older answer arriving later is ignored.
  private request = 0;

  constructor() {
    void this.load();
  }

  protected start(): void {
    for (const field of [
      this.code,
      this.currency,
      this.value,
      this.maxDiscount,
      this.minimumSpend,
      this.validFrom,
      this.validUntil,
      this.maxUses,
      this.reason,
    ]) {
      field.set('');
    }
    this.product.set('Any');
    this.kind.set('Percent');
    this.maxUsesPerCustomer.set('1');
    this.listed.set(false);
    this.invalid.set(null);
    this.message.set(null);
    this.idempotencyKey = null;
    this.drafting.set(true);
  }

  protected cancel(): void {
    this.drafting.set(false);
    this.invalid.set(null);
    this.idempotencyKey = null;
  }

  protected edit(field: { set(value: string): void }, value: string): void {
    field.set(value);
    this.idempotencyKey = null;
  }

  protected list(listed: boolean): void {
    this.listed.set(listed);
    this.idempotencyKey = null;
  }

  /** The session and the proposer are both named "staff:{id}" by the server. */
  protected own(code: PromoCodeResponse): boolean {
    return code.proposedBy === this.session.staffId();
  }

  protected async filter(status: string): Promise<void> {
    this.status.set(status);
    this.detail.set(null);
    await this.load();
  }

  protected more(): Promise<void> {
    return this.load(this.nextCursor());
  }

  protected async open(promoCodeId: string): Promise<void> {
    if (this.busy()) {
      return;
    }
    this.busy.set(true);
    this.message.set(null);
    try {
      this.detail.set(await this.api.invoke(getPromoCode, { promoCodeId }));
    } catch (error) {
      this.message.set({ text: describeProblem(error, promoProblems), error: true });
    } finally {
      this.busy.set(false);
    }
  }

  protected async propose(event: Event): Promise<void> {
    event.preventDefault();
    const proposal = this.proposal();
    this.invalid.set(typeof proposal === 'string' ? proposal : null);
    if (typeof proposal === 'string' || this.busy()) {
      return;
    }
    this.idempotencyKey ??= crypto.randomUUID();
    const key = this.idempotencyKey;
    await this.act(async () => {
      const proposed = await this.api.invoke(proposePromoCode, {
        'Idempotency-Key': key,
        body: proposal,
      });
      this.idempotencyKey = null;
      this.drafting.set(false);
      return {
        code: proposed,
        text: `${proposed.code} proposed: customers can use it once a different person approves it.`,
      };
    });
  }

  protected decide(promoCodeId: string, approve: boolean, reason: string): Promise<void> {
    return this.act(async () => {
      const code = await this.api.invoke(decidePromoCode, {
        promoCodeId,
        body: { approve, reason },
      });
      return {
        code,
        text: approve
          ? `${code.code} approved: customers can use it between its dates.`
          : `${code.code} rejected: nobody can use it.`,
      };
    });
  }

  protected withdraw(promoCodeId: string, reason: string): Promise<void> {
    return this.act(async () => {
      const code = await this.api.invoke(withdrawPromoCode, { promoCodeId, body: { reason } });
      return { code, text: `${code.code} withdrawn: nobody can use it.` };
    });
  }

  protected retire(promoCodeId: string, reason: string): Promise<void> {
    return this.act(async () => {
      const code = await this.api.invoke(retirePromoCode, { promoCodeId, body: { reason } });
      return { code, text: `${code.code} retired: no new bookings can use it.` };
    });
  }

  protected productText(code: PromoCodeResponse): string {
    const product =
      code.product === 'Any'
        ? 'Flights and hotels'
        : code.product === 'Hotel'
          ? 'Hotels'
          : 'Flights';
    return `${product} in ${code.currency}`;
  }

  protected discountText(code: PromoCodeResponse): string {
    if (code.kind !== 'Percent') {
      return this.amount(code.value, code.currency);
    }
    return code.maxDiscount
      ? `${code.value}%, at most ${this.amount(code.maxDiscount, code.currency)}`
      : `${code.value}%`;
  }

  protected amount(amount: string, currency: string): string {
    return this.money.transform({ amount, currency });
  }

  // The same checks as the server (which checks again), so a mistake is shown before anything is sent.
  private proposal(): PromoCodeProposalRequest | string {
    const code = this.code().trim().toUpperCase();
    const currency = this.currency().trim().toUpperCase();
    const percent = this.kind() === 'Percent';
    const value = this.value().trim();
    const maxDiscount = percent ? this.maxDiscount().trim() : '';
    const minimumSpend = this.minimumSpend().trim();
    const reason = this.reason().trim();
    if (!promoCodePattern.test(code)) {
      return 'Give a code of 4 to 20 letters, digits or hyphens.';
    }
    if (!currencyPattern.test(currency)) {
      return 'Give the currency as its three-letter ISO code, such as TND.';
    }
    if (percent && (!percentPattern.test(value) || Number(value) <= 0 || Number(value) >= 100)) {
      return 'Give the percent from 0.01 to 99.99, with up to 2 decimals.';
    }
    if (
      [...(percent ? [] : [value]), ...[maxDiscount, minimumSpend].filter((a) => a !== '')].some(
        (a) => !pricingAmountPattern.test(a) || Number(a) <= 0,
      )
    ) {
      return 'Give each amount as more than 0, such as 20 or 20.500.';
    }
    const validFrom = utcInstant(this.validFrom());
    const validUntil = utcInstant(this.validUntil());
    if (!validFrom || !validUntil || validUntil <= validFrom) {
      return 'Give a start and an end, with the end after the start.';
    }
    const maxUses = uses(this.maxUses());
    const maxUsesPerCustomer = uses(this.maxUsesPerCustomer());
    if (!maxUses || !maxUsesPerCustomer || maxUsesPerCustomer > maxUses) {
      return 'Give the uses as whole numbers from 1 to 1000000, with no more per customer than in total.';
    }
    if (!reasonPattern.test(reason)) {
      return 'Give a ticket reference: 3 to 200 letters, digits, spaces or . _ : / # -.';
    }
    return {
      code,
      product: this.product(),
      currency,
      kind: this.kind(),
      value,
      maxDiscount: maxDiscount || null,
      minimumSpend: minimumSpend || null,
      listed: this.listed(),
      validFrom,
      validUntil,
      maxUses,
      maxUsesPerCustomer,
      reason,
    };
  }

  private async act(
    action: () => Promise<{ code: PromoCodeResponse; text: string }>,
  ): Promise<void> {
    if (this.busy()) {
      return;
    }
    this.busy.set(true);
    try {
      const { code, text } = await action();
      this.message.set({ text, error: false });
      // Read again for the use counts and the decision; the action itself is done either way.
      const [detail] = await Promise.all([
        this.api.invoke(getPromoCode, { promoCodeId: code.promoCodeId }).catch(() => null),
        this.load(),
      ]);
      this.detail.set(detail);
    } catch (error) {
      if (problemType(error) === 'idempotency-conflict') {
        this.idempotencyKey = null; // sending again is a new request
      }
      this.message.set({ text: describeProblem(error, promoProblems), error: true });
    } finally {
      this.busy.set(false);
    }
  }

  private async load(cursor: string | null = null): Promise<void> {
    const request = ++this.request;
    try {
      const page = await this.api.invoke(listPromoCodes, {
        status: this.status() || undefined,
        cursor: cursor ?? undefined,
        limit: 50,
      });
      if (request !== this.request) {
        return;
      }
      this.codes.update((codes) => (cursor ? [...codes, ...page.promoCodes] : page.promoCodes));
      this.nextCursor.set(page.nextCursor);
      this.state.set('loaded');
    } catch {
      if (request === this.request) {
        this.state.set('error');
      }
    }
  }
}

/** A datetime-local value ("2027-01-31T23:59") meant as UTC, as an ISO instant; null when it is not one. */
function utcInstant(value: string): string | null {
  const instant = new Date(`${value}Z`);
  return value && !Number.isNaN(instant.getTime()) ? instant.toISOString() : null;
}

function uses(value: string): number | null {
  const text = value.trim();
  return /^\d{1,7}$/.test(text) && Number(text) >= 1 && Number(text) <= maxUsesLimit
    ? Number(text)
    : null;
}
