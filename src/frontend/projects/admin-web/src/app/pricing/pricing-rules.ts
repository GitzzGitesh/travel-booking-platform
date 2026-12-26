import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import {
  Api,
  decidePricingChange,
  listPricingChanges,
  listPricingRules,
  proposePricingChange,
  withdrawPricingChange,
} from '@travel-booking/admin-api-client';
import type {
  PricingCabin,
  PricingChangeAction,
  PricingChangeRequest,
  PricingChangeResponse,
  PricingProduct,
  PricingRuleResponse,
  PricingTermsResponse,
} from '@travel-booking/admin-api-client';
import { MoneyPipe } from '../shared/money';
import { describeProblem, problemType } from '../shared/problems';
import { ReasonForm, reasonPattern } from '../shared/reason-form';
import { StaffSession } from '../staff-session';

/** The server's formats (PricingChangeRequest): a percent with up to 2 decimals, amounts with up to 4. */
export const percentPattern = /^\d{1,3}(\.\d{1,2})?$/;
export const pricingAmountPattern = /^\d{1,5}(\.\d{1,4})?$/;
const codePattern = /^[A-Z]{3}$/;

const pricingProblems: Record<string, string> = {
  'not-found': 'This pricing rule or change was not found. Reload the page.',
  'idempotency-conflict':
    'This proposal was already sent with other details. Check it and send it again.',
  'pricing-change-pending':
    'A change for this scope is already waiting for a decision: decide or withdraw it first.',
  'pricing-rule-exists': 'This scope already has an active rule: propose an update to it instead.',
  'stale-proposal':
    'The rule changed since this was proposed or read. Reload and propose again from its current version.',
  'already-decided': 'This change was already decided.',
  'request-expired': 'This change waited too long to be approved: propose it again.',
  'self-approval-not-allowed': 'Nobody approves or rejects their own pricing change.',
  'withdrawal-only': 'Only the person who proposed a change can withdraw it.',
  'staff-account-required': 'A staff account is required.',
  'invalid-request':
    'The server refused the proposal: check the scope, the amounts (no more decimals than the currency has) and the ticket reference.',
};

const cabins: { value: Exclude<PricingCabin, null>; label: string }[] = [
  { value: 'Economy', label: 'Economy' },
  { value: 'PremiumEconomy', label: 'Premium economy' },
  { value: 'Business', label: 'Business' },
  { value: 'First', label: 'First' },
];

type Draft = {
  kind: Exclude<PricingChangeAction, null>;
  rule: PricingRuleResponse | null;
};

/**
 * Markup and service-fee rules (ADR 0038), with maker-checker: one person proposes a new rule, a change or a
 * retirement, with a ticket reference; a different person approves or rejects it. The rule applies to prices from its
 * approval on. Proposing carries an idempotency key kept until the server answers, so a retry after a lost answer never
 * proposes twice. The server enforces every rule (self-approval, one pending change per scope, the version a change was
 * based on); this page only offers what the permissions allow.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, ReasonForm],
  selector: 'adm-pricing-rules',
  template: `
    <h1>Pricing rules</h1>
    <p>
      Our markup and service fee on flights and hotels. One rule applies to an offer: the most
      specific for its product and currency (route and cabin, then route, then cabin, then the
      default). Without a rule in the offer's currency, nothing is added.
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
    @if (state() === 'error') {
      <p class="alert alert-error" role="alert">
        The rules could not be loaded. Try again shortly.
      </p>
    }

    <section aria-labelledby="active-rules">
      <h2 id="active-rules">Active rules</h2>
      <div class="table-scroll">
        <table>
          <thead>
            <tr>
              <th scope="col">Scope</th>
              <th scope="col">Markup</th>
              <th scope="col">Service fee</th>
              <th scope="col">Version</th>
              <th scope="col">Active since (UTC)</th>
              @if (session.can('pricing.propose')) {
                <th scope="col">Actions</th>
              }
            </tr>
          </thead>
          <tbody>
            @for (rule of rules(); track rule.ruleId) {
              <tr>
                <td>{{ scopeText(rule) }}</td>
                <td>{{ markupText(rule.terms, rule.currency, rule.product === 'Hotel') }}</td>
                <td>{{ feeText(rule.terms, rule.currency, rule.product === 'Hotel') }}</td>
                <td>v{{ rule.version }}</td>
                <td>{{ rule.activeSince | date: 'yyyy-MM-dd HH:mm' : 'UTC' }}</td>
                @if (session.can('pricing.propose')) {
                  <td class="row-actions">
                    <button
                      class="btn btn-outline"
                      type="button"
                      [disabled]="busy()"
                      [attr.aria-label]="'Change the rule for ' + scopeText(rule)"
                      (click)="start('Update', rule)"
                    >
                      Change
                    </button>
                    <button
                      class="btn btn-outline"
                      type="button"
                      [disabled]="busy()"
                      [attr.aria-label]="'Retire the rule for ' + scopeText(rule)"
                      (click)="start('Retire', rule)"
                    >
                      Retire
                    </button>
                  </td>
                }
              </tr>
            } @empty {
              @if (state() === 'loaded') {
                <tr>
                  <td [attr.colspan]="session.can('pricing.propose') ? 6 : 5">
                    No rules: nothing is added to any price.
                  </td>
                </tr>
              }
            }
          </tbody>
        </table>
      </div>
      @if (state() === 'loading') {
        <p role="status">Loading…</p>
      }
      @if (session.can('pricing.propose') && !draft()) {
        <button class="btn btn-primary" type="button" (click)="start('Create', null)">
          Propose a new rule
        </button>
      }
    </section>

    @if (draft(); as draft) {
      <section aria-labelledby="proposal">
        <h2 id="proposal">{{ draftHeading(draft) }}</h2>
        <form class="propose-form" (submit)="propose($event)" novalidate>
          @if (draft.kind === 'Create') {
            <fieldset>
              <legend>Product</legend>
              <label>
                <input
                  type="radio"
                  name="pricing-product"
                  [checked]="product() === 'Flight'"
                  [disabled]="busy()"
                  (change)="edit(product, 'Flight')"
                />
                Flights
              </label>
              <label>
                <input
                  type="radio"
                  name="pricing-product"
                  [checked]="product() === 'Hotel'"
                  [disabled]="busy()"
                  (change)="edit(product, 'Hotel')"
                />
                Hotels
              </label>
            </fieldset>
            <label for="pricing-currency">Currency (ISO code, such as TND)</label>
            <input
              id="pricing-currency"
              name="currency"
              type="text"
              autocomplete="off"
              maxlength="3"
              [disabled]="busy()"
              [value]="currency()"
              (input)="edit(currency, $any($event.target).value)"
            />
            @if (product() === 'Flight') {
              <label for="pricing-origin">From airport (IATA, optional)</label>
              <input
                id="pricing-origin"
                name="origin"
                type="text"
                autocomplete="off"
                maxlength="3"
                aria-describedby="pricing-route-hint"
                [disabled]="busy()"
                [value]="origin()"
                (input)="edit(origin, $any($event.target).value)"
              />
              <label for="pricing-destination">To airport (IATA, optional)</label>
              <input
                id="pricing-destination"
                name="destination"
                type="text"
                autocomplete="off"
                maxlength="3"
                aria-describedby="pricing-route-hint"
                [disabled]="busy()"
                [value]="destination()"
                (input)="edit(destination, $any($event.target).value)"
              />
              <span class="hint" id="pricing-route-hint"
                >Both airports or neither; the outbound direction only.</span
              >
              <label for="pricing-cabin">Cabin</label>
              <select
                id="pricing-cabin"
                name="cabin"
                [disabled]="busy()"
                (change)="edit(cabin, $any($event.target).value)"
              >
                <option value="" [selected]="cabin() === ''">Any cabin</option>
                @for (option of cabins; track option.value) {
                  <option [value]="option.value" [selected]="cabin() === option.value">
                    {{ option.label }}
                  </option>
                }
              </select>
            }
          } @else if (draft.rule; as rule) {
            <p>
              {{ scopeText(rule) }}, version {{ rule.version }}: now
              {{ markupText(rule.terms, rule.currency, rule.product === 'Hotel') }};
              {{ feeText(rule.terms, rule.currency, rule.product === 'Hotel') }}.
            </p>
          }

          @if (draft.kind !== 'Retire') {
            <label for="pricing-percent">Markup percent (0 to 100)</label>
            <input
              id="pricing-percent"
              name="markupPercent"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              maxlength="6"
              [disabled]="busy()"
              [value]="markupPercent()"
              (input)="edit(markupPercent, $any($event.target).value)"
            />
            <label for="pricing-fixed">{{
              product() === 'Hotel' ? 'Fixed markup per stay' : 'Fixed markup per passenger'
            }}</label>
            <input
              id="pricing-fixed"
              name="markupFixed"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              maxlength="10"
              [disabled]="busy()"
              [value]="markupFixed()"
              (input)="edit(markupFixed, $any($event.target).value)"
            />
            <label for="pricing-fee-booking">Service fee per booking</label>
            <input
              id="pricing-fee-booking"
              name="serviceFeePerBooking"
              type="text"
              inputmode="decimal"
              autocomplete="off"
              maxlength="10"
              [disabled]="busy()"
              [value]="feePerBooking()"
              (input)="edit(feePerBooking, $any($event.target).value)"
            />
            @if (product() === 'Flight') {
              <label for="pricing-fee-passenger">Service fee per passenger</label>
              <input
                id="pricing-fee-passenger"
                name="serviceFeePerPassenger"
                type="text"
                inputmode="decimal"
                autocomplete="off"
                maxlength="10"
                [disabled]="busy()"
                [value]="feePerPassenger()"
                (input)="edit(feePerPassenger, $any($event.target).value)"
              />
            }
          }
          <label for="pricing-reason">Ticket reference</label>
          <input
            id="pricing-reason"
            name="reason"
            type="text"
            autocomplete="off"
            maxlength="200"
            aria-describedby="pricing-reason-hint"
            [disabled]="busy()"
            [value]="reason()"
            (input)="edit(reason, $any($event.target).value)"
          />
          <span class="hint" id="pricing-reason-hint"
            >A ticket or case reference: never personal data. Whoever proposes cannot approve.</span
          >
          @if (invalid(); as invalid) {
            <p class="alert alert-error" role="alert">{{ invalid }}</p>
          }
          <div class="row-actions">
            <button class="btn btn-primary" type="submit" [disabled]="busy()">
              {{ draft.kind === 'Retire' ? 'Propose the retirement' : 'Propose' }}
            </button>
            <button class="btn btn-outline" type="button" [disabled]="busy()" (click)="cancel()">
              Cancel
            </button>
          </div>
        </form>
      </section>
    }

    <section aria-labelledby="pending-changes">
      <h2 id="pending-changes">Waiting for a decision</h2>
      @for (change of pending(); track change.changeId) {
        <article class="change" [attr.aria-labelledby]="'change-' + change.changeId">
          <h3 [id]="'change-' + change.changeId">
            {{
              change.kind === 'Create'
                ? 'New rule'
                : change.kind === 'Update'
                  ? 'Change'
                  : 'Retirement'
            }}:
            {{ scopeText(change) }}
          </h3>
          <dl>
            <dt>Before</dt>
            <dd>{{ beforeText(change) }}</dd>
            <dt>After</dt>
            <dd>{{ afterText(change) }}</dd>
            <dt>Proposed</dt>
            <dd>
              {{ change.requestedAt | date: 'yyyy-MM-dd HH:mm' : 'UTC' }} UTC by
              <span class="mono">{{ change.requestedBy }}</span>
              @if (own(change)) {
                (you)
              }
            </dd>
            <dt>Reference</dt>
            <dd>{{ change.reason }}</dd>
          </dl>
          @if (session.can('pricing.approve') && !own(change)) {
            <adm-reason-form
              label="Ticket reference to approve the change"
              action="Approve change"
              primary
              [busy]="busy()"
              (submitted)="decide(change.changeId, true, $event)"
            />
            <adm-reason-form
              label="Ticket reference to reject the change"
              action="Reject change"
              [busy]="busy()"
              (submitted)="decide(change.changeId, false, $event)"
            />
          }
          @if (session.can('pricing.propose') && own(change)) {
            <p class="hint">A different person approves or rejects your proposal.</p>
            <adm-reason-form
              label="Ticket reference to withdraw your proposal"
              action="Withdraw proposal"
              [busy]="busy()"
              (submitted)="withdraw(change.changeId, $event)"
            />
          }
        </article>
      } @empty {
        @if (state() === 'loaded') {
          <p>Nothing is waiting.</p>
        }
      }
    </section>
  `,
  styles: `
    .propose-form {
      display: grid;
      gap: var(--space-2);
      max-width: 40rem;
    }
    .propose-form fieldset label {
      display: block;
    }
    .hint {
      font-size: var(--text-sm);
    }
    .row-actions {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-2);
    }
    .change {
      display: grid;
      gap: var(--space-2);
      padding-block: var(--space-3);
      border-block-start: 1px solid currentColor;
    }
    .change dl {
      display: grid;
      grid-template-columns: max-content 1fr;
      gap: var(--space-1) var(--space-3);
      margin: 0;
    }
    .change dd {
      margin: 0;
    }
  `,
})
export class PricingRules {
  private readonly api = inject(Api);
  protected readonly session = inject(StaffSession);
  private readonly money = new MoneyPipe();
  protected readonly cabins = cabins;

  protected readonly rules = signal<PricingRuleResponse[]>([]);
  protected readonly pending = signal<PricingChangeResponse[]>([]);
  protected readonly state = signal<'loading' | 'loaded' | 'error'>('loading');
  protected readonly busy = signal(false);
  protected readonly message = signal<{ text: string; error: boolean } | null>(null);
  protected readonly invalid = signal<string | null>(null);

  protected readonly draft = signal<Draft | null>(null);
  protected readonly product = signal<Exclude<PricingProduct, null>>('Flight');
  protected readonly currency = signal('');
  protected readonly origin = signal('');
  protected readonly destination = signal('');
  protected readonly cabin = signal('');
  protected readonly markupPercent = signal('0');
  protected readonly markupFixed = signal('0');
  protected readonly feePerBooking = signal('0');
  protected readonly feePerPassenger = signal('0');
  protected readonly reason = signal('');

  /** The signed-in staff member, as the server names the requester ("staff:{id}"). */
  private readonly me = computed(() => {
    const id = this.session.staffId();
    return id ? `staff:${id}` : null;
  });

  // Kept until the server answers; a changed request gets a new key, so a replay never carries other details.
  private idempotencyKey: string | null = null;

  constructor() {
    void this.load();
  }

  /** Opens the proposal form: a new rule, or a change or retirement of this rule at its current version. */
  protected start(kind: Draft['kind'], rule: PricingRuleResponse | null): void {
    this.draft.set({ kind, rule });
    this.product.set(rule?.product === 'Hotel' ? 'Hotel' : 'Flight');
    this.currency.set(rule?.currency ?? '');
    this.origin.set(rule?.origin ?? '');
    this.destination.set(rule?.destination ?? '');
    this.cabin.set(rule?.cabin ?? '');
    this.markupPercent.set(rule?.terms.markupPercent ?? '0');
    this.markupFixed.set(rule?.terms.markupFixed ?? '0');
    this.feePerBooking.set(rule?.terms.serviceFeePerBooking ?? '0');
    this.feePerPassenger.set(rule?.terms.serviceFeePerPassenger ?? '0');
    this.reason.set('');
    this.invalid.set(null);
    this.message.set(null);
    this.idempotencyKey = null;
  }

  protected cancel(): void {
    this.draft.set(null);
    this.invalid.set(null);
    this.idempotencyKey = null;
  }

  protected edit(field: { set(value: string): void }, value: string): void {
    field.set(value);
    this.idempotencyKey = null;
  }

  protected own(change: PricingChangeResponse): boolean {
    return this.me() !== null && change.requestedBy === this.me();
  }

  protected async propose(event: Event): Promise<void> {
    event.preventDefault();
    const request = this.request();
    this.invalid.set(typeof request === 'string' ? request : null);
    if (typeof request === 'string' || this.busy()) {
      return;
    }
    this.idempotencyKey ??= crypto.randomUUID();
    const key = this.idempotencyKey;
    await this.act(async () => {
      await this.api.invoke(proposePricingChange, { 'Idempotency-Key': key, body: request });
      this.idempotencyKey = null;
      this.draft.set(null);
      return 'Proposed: it applies once a different person approves it.';
    });
  }

  protected decide(changeId: string, approve: boolean, reason: string): Promise<void> {
    return this.act(async () => {
      await this.api.invoke(decidePricingChange, { changeId, body: { approve, reason } });
      return approve
        ? 'Approved: new prices use it from now on. Orders already made keep their price.'
        : 'Rejected: nothing changes.';
    });
  }

  protected withdraw(changeId: string, reason: string): Promise<void> {
    return this.act(async () => {
      await this.api.invoke(withdrawPricingChange, { changeId, body: { reason } });
      return 'Proposal withdrawn: nothing changes.';
    });
  }

  protected draftHeading(draft: Draft): string {
    return draft.kind === 'Create'
      ? 'Propose a new rule'
      : draft.kind === 'Update'
        ? 'Propose a change'
        : 'Propose retiring this rule';
  }

  protected scopeText(scope: {
    product: string;
    currency: string;
    origin: string | null;
    destination: string | null;
    cabin: string | null;
  }): string {
    const parts = [`${scope.product === 'Hotel' ? 'Hotels' : 'Flights'} in ${scope.currency}`];
    if (scope.origin && scope.destination) {
      parts.push(`${scope.origin} → ${scope.destination}`);
    }
    if (scope.cabin) {
      parts.push(cabins.find((c) => c.value === scope.cabin)?.label ?? scope.cabin);
    }
    if (parts.length === 1 && scope.product !== 'Hotel') {
      parts.push('every route and cabin');
    }
    return parts.join(', ');
  }

  protected markupText(terms: PricingTermsResponse, currency: string, hotel = false): string {
    const per = hotel ? 'per stay' : 'per passenger';
    return `markup ${terms.markupPercent}% + ${this.amount(terms.markupFixed, currency)} ${per}`;
  }

  protected feeText(terms: PricingTermsResponse, currency: string, hotel = false): string {
    const booking = `${this.amount(terms.serviceFeePerBooking, currency)} per booking`;
    return hotel
      ? `service fee ${booking}`
      : `service fee ${booking} + ${this.amount(terms.serviceFeePerPassenger, currency)} per passenger`;
  }

  /** The active rule's terms the change would replace (the version it was based on, if still current). */
  protected beforeText(change: PricingChangeResponse): string {
    if (change.kind === 'Create') {
      return 'No rule: nothing added.';
    }
    const rule = this.rules().find((r) => r.ruleId === change.ruleId);
    if (!rule) {
      return 'The rule is no longer active.';
    }
    const stale = rule.version !== change.baseVersion ? ' (changed since this was proposed)' : '';
    return `v${rule.version}: ${this.termsText(rule.terms, rule.currency, rule.product)}${stale}`;
  }

  protected afterText(change: PricingChangeResponse): string {
    if (change.kind === 'Retire' || !change.proposedTerms) {
      return 'Retired: nothing added for this scope (a less specific rule may apply).';
    }
    return this.termsText(change.proposedTerms, change.currency, change.product);
  }

  private termsText(terms: PricingTermsResponse, currency: string, product: string): string {
    const hotel = product === 'Hotel';
    return `${this.markupText(terms, currency, hotel)}; ${this.feeText(terms, currency, hotel)}`;
  }

  private amount(amount: string, currency: string): string {
    return this.money.transform({ amount, currency });
  }

  // The same checks as the server (which checks again), so a mistake is shown before anything is sent.
  private request(): PricingChangeRequest | string {
    const draft = this.draft();
    if (!draft) {
      return 'Choose what to propose.';
    }
    const reason = this.reason().trim();
    if (!reasonPattern.test(reason)) {
      return 'Give a ticket reference: 3 to 200 letters, digits, spaces or . _ : / # -.';
    }
    const product = this.product();
    const currency = this.currency().trim().toUpperCase();
    const origin = this.origin().trim().toUpperCase();
    const destination = this.destination().trim().toUpperCase();
    const cabin = (this.cabin() || null) as PricingCabin;
    if (!codePattern.test(currency)) {
      return 'Give the currency as its three-letter ISO code, such as TND.';
    }
    if (product === 'Flight' && (origin || destination)) {
      if (!codePattern.test(origin) || !codePattern.test(destination)) {
        return 'Give both airports as three-letter IATA codes, or neither.';
      }
    }
    const scope = {
      product,
      currency,
      origin: product === 'Flight' && origin ? origin : null,
      destination: product === 'Flight' && destination ? destination : null,
      cabin: product === 'Flight' ? cabin : null,
    };
    if (draft.kind === 'Retire') {
      return {
        kind: 'Retire',
        ruleId: draft.rule?.ruleId ?? null,
        baseVersion: draft.rule?.version ?? null,
        ...scope,
        reason,
      };
    }
    const markupPercent = this.markupPercent().trim();
    const markupFixed = this.markupFixed().trim();
    const serviceFeePerBooking = this.feePerBooking().trim();
    const serviceFeePerPassenger = product === 'Flight' ? this.feePerPassenger().trim() : '0';
    if (!percentPattern.test(markupPercent) || Number(markupPercent) > 100) {
      return 'Give the markup percent from 0 to 100, with up to 2 decimals.';
    }
    if (
      ![markupFixed, serviceFeePerBooking, serviceFeePerPassenger].every((a) =>
        pricingAmountPattern.test(a),
      )
    ) {
      return 'Give each amount as 0 or more, such as 2 or 2.500.';
    }
    return {
      kind: draft.kind,
      ruleId: draft.rule?.ruleId ?? null,
      baseVersion: draft.rule?.version ?? null,
      ...scope,
      markupPercent,
      markupFixed,
      serviceFeePerBooking,
      serviceFeePerPassenger,
      reason,
    };
  }

  private async act(action: () => Promise<string>): Promise<void> {
    if (this.busy()) {
      return;
    }
    this.busy.set(true);
    try {
      this.message.set({ text: await action(), error: false });
      await this.load();
    } catch (error) {
      if (problemType(error) === 'idempotency-conflict') {
        this.idempotencyKey = null; // sending again is a new request
      }
      this.message.set({ text: describeProblem(error, pricingProblems), error: true });
    } finally {
      this.busy.set(false);
    }
  }

  private async load(): Promise<void> {
    try {
      const [rules, changes] = await Promise.all([
        this.api.invoke(listPricingRules, { limit: 100 }),
        this.api.invoke(listPricingChanges, { status: 'Pending', limit: 100 }),
      ]);
      this.rules.set(rules.rules);
      this.pending.set(changes.changes);
      this.state.set('loaded');
    } catch {
      this.state.set('error');
    }
  }
}
