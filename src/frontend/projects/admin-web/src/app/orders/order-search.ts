import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, ParamMap, Router, RouterLink } from '@angular/router';
import { Api, searchOrdersForOperations } from '@travel-booking/admin-api-client';
import type {
  AdminOrderSummary,
  SearchOrdersForOperations$Params,
} from '@travel-booking/admin-api-client';
import { describeProblem } from '../shared/problems';
import { StatusBadge } from '../shared/status';
import { StaffSession } from '../staff-session';

/** The item states the server filters on (Modules.Orders OrderItemStatus); an order matches when any item is in it. */
export const itemStatuses = [
  'Draft',
  'AwaitingPayment',
  'Abandoned',
  'Booking',
  'PendingConfirmation',
  'ManualReview',
  'Confirmed',
  'Failed',
  'Cancelled',
  'Ticketing',
  'Fulfilled',
  'FulfilmentFailed',
  'CancellationPending',
] as const;

export const products = ['Flight', 'Hotel'] as const;

/** The server's longest created-date range (AdminOrderEndpoints.MaxSearchDays). */
export const maxSearchDays = 92;

const pageSize = 20;

/** The criteria as they stand in the URL and the form: every value a string, '' when not given. */
interface Criteria {
  q: string;
  ticketNumber: string;
  surname: string;
  createdFrom: string;
  createdTo: string;
  itemStatus: string;
  product: string;
}

type Field = 'q' | 'ticketNumber' | 'surname' | 'createdFrom' | 'createdTo';

const empty: Criteria = {
  q: '',
  ticketNumber: '',
  surname: '',
  createdFrom: '',
  createdTo: '',
  itemStatus: '',
  product: '',
};

const fieldMessages: Record<Field, string> = {
  q: 'Use 3 to 100 letters, digits or hyphens.',
  ticketNumber: 'Use 3 to 20 letters, digits, hyphens or spaces.',
  surname: 'Use 2 to 60 letters, spaces, hyphens or apostrophes.',
  createdFrom: 'A date is needed when you give an end date.',
  createdTo: `On or after the start date, and at most ${maxSearchDays} days in all.`,
};

const searchProblems: Record<string, string> = {
  'search-criteria-required':
    'Enter a booking reference or order id, a ticket number, a surname or a start date.',
  'invalid-date-range': `The dates are UTC days; the end is on or after the start, at most ${maxSearchDays} days in all.`,
  'invalid-query': 'The server refused a search term: check the fields.',
  'invalid-cursor': 'The search changed: search again.',
  'customers-read-required': 'Your account may not search by a traveller surname.',
};

const day = /^\d{4}-\d{2}-\d{2}$/;

/** The server's input rules, checked first so a person sees the field at fault; the server checks them again. */
export function validate(criteria: Criteria, canSearchBySurname: boolean): Set<Field> {
  const invalid = new Set<Field>();
  if (criteria.q && !/^[A-Za-z0-9-]{3,100}$/.test(criteria.q)) {
    invalid.add('q');
  }
  if (
    criteria.ticketNumber &&
    (!/^[A-Za-z0-9 -]{1,20}$/.test(criteria.ticketNumber) ||
      criteria.ticketNumber.replace(/[- ]/g, '').length < 3)
  ) {
    invalid.add('ticketNumber');
  }
  if (
    canSearchBySurname &&
    criteria.surname &&
    !(/^[A-Za-z '-]{2,60}$/.test(criteria.surname) && /[A-Za-z]/.test(criteria.surname))
  ) {
    invalid.add('surname');
  }
  if (criteria.createdTo && !criteria.createdFrom) {
    invalid.add('createdFrom');
  }
  if (criteria.createdFrom && !day.test(criteria.createdFrom)) {
    invalid.add('createdFrom');
  }
  if (criteria.createdFrom && criteria.createdTo) {
    const days = (Date.parse(criteria.createdTo) - Date.parse(criteria.createdFrom)) / 86_400_000;
    if (!day.test(criteria.createdTo) || !(days >= 0 && days < maxSearchDays)) {
      invalid.add('createdTo');
    }
  }
  return invalid;
}

function fromParams(params: ParamMap): Criteria {
  const criteria = { ...empty };
  for (const key of Object.keys(empty) as (keyof Criteria)[]) {
    criteria[key] = params.get(key)?.trim() ?? '';
  }
  return criteria;
}

function hasTerm(criteria: Criteria, canSearchBySurname: boolean): boolean {
  return !!(
    criteria.q ||
    criteria.ticketNumber ||
    (canSearchBySurname && criteria.surname) ||
    criteria.createdFrom
  );
}

let nextId = 0;

/**
 * BO-1 (ADM-09): find orders by what staff have in hand, a booking reference (PNR) or order id, a ticket number, a
 * traveller's surname (with customers.read), a created-date range in UTC days, an item status and a product. The
 * criteria live in the URL, so a search can be reloaded, shared with a colleague or opened from the back button. The
 * results show our ids and statuses, never a traveller's name.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, RouterLink, StatusBadge],
  selector: 'adm-order-search',
  template: `
    <h1>Find orders</h1>
    <form class="order-search" role="search" novalidate (submit)="submit($event)">
      <div class="field">
        <label [for]="ids.q">Booking reference (PNR) or order id</label>
        <input
          [id]="ids.q"
          name="q"
          type="text"
          autocomplete="off"
          spellcheck="false"
          maxlength="100"
          [attr.aria-invalid]="invalid().has('q')"
          [attr.aria-describedby]="invalid().has('q') ? ids.q + '-error' : null"
          [value]="form().q"
          (input)="set('q', $event)"
        />
        @if (invalid().has('q')) {
          <span class="error" [id]="ids.q + '-error'">{{ messages.q }}</span>
        }
      </div>
      <div class="field">
        <label [for]="ids.ticketNumber">Ticket number</label>
        <input
          [id]="ids.ticketNumber"
          name="ticketNumber"
          type="text"
          autocomplete="off"
          spellcheck="false"
          maxlength="20"
          [attr.aria-invalid]="invalid().has('ticketNumber')"
          [attr.aria-describedby]="
            invalid().has('ticketNumber') ? ids.ticketNumber + '-error' : null
          "
          [value]="form().ticketNumber"
          (input)="set('ticketNumber', $event)"
        />
        @if (invalid().has('ticketNumber')) {
          <span class="error" [id]="ids.ticketNumber + '-error'">{{ messages.ticketNumber }}</span>
        }
      </div>
      @if (canSearchBySurname) {
        <div class="field">
          <label [for]="ids.surname">Traveller surname</label>
          <input
            [id]="ids.surname"
            name="surname"
            type="text"
            autocomplete="off"
            spellcheck="false"
            maxlength="60"
            [attr.aria-invalid]="invalid().has('surname')"
            [attr.aria-describedby]="ids.surname + '-hint'"
            [value]="form().surname"
            (input)="set('surname', $event)"
          />
          <span class="hint" [id]="ids.surname + '-hint'">
            @if (invalid().has('surname')) {
              <strong>{{ messages.surname }}</strong>
            } @else {
              The whole surname as on the booking.
            }
          </span>
        </div>
      }
      <div class="field">
        <label [for]="ids.createdFrom">Created from (UTC)</label>
        <input
          [id]="ids.createdFrom"
          name="createdFrom"
          type="date"
          [attr.aria-invalid]="invalid().has('createdFrom')"
          [attr.aria-describedby]="invalid().has('createdFrom') ? ids.createdFrom + '-error' : null"
          [value]="form().createdFrom"
          (input)="set('createdFrom', $event)"
        />
        @if (invalid().has('createdFrom')) {
          <span class="error" [id]="ids.createdFrom + '-error'">{{ messages.createdFrom }}</span>
        }
      </div>
      <div class="field">
        <label [for]="ids.createdTo">Created to (UTC)</label>
        <input
          [id]="ids.createdTo"
          name="createdTo"
          type="date"
          [attr.aria-invalid]="invalid().has('createdTo')"
          [attr.aria-describedby]="ids.createdTo + '-hint'"
          [value]="form().createdTo"
          (input)="set('createdTo', $event)"
        />
        <span class="hint" [id]="ids.createdTo + '-hint'">
          @if (invalid().has('createdTo')) {
            <strong>{{ messages.createdTo }}</strong>
          } @else {
            Empty means today. At most {{ maxDays }} days in all.
          }
        </span>
      </div>
      <div class="field">
        <label [for]="ids.itemStatus">Item status</label>
        <select
          [id]="ids.itemStatus"
          name="itemStatus"
          [value]="form().itemStatus"
          (change)="set('itemStatus', $event)"
        >
          <option value="">Any</option>
          @for (status of statuses; track status) {
            <option [value]="status" [selected]="status === form().itemStatus">{{ status }}</option>
          }
        </select>
      </div>
      <div class="field">
        <label [for]="ids.product">Product</label>
        <select
          [id]="ids.product"
          name="product"
          [value]="form().product"
          (change)="set('product', $event)"
        >
          <option value="">Any</option>
          @for (product of products; track product) {
            <option [value]="product" [selected]="product === form().product">
              {{ product }}
            </option>
          }
        </select>
      </div>
      <div class="buttons">
        <button class="btn btn-primary" type="submit" [disabled]="loading()">Search</button>
        <button class="btn btn-outline" type="button" (click)="clear()">Clear</button>
      </div>
    </form>

    @if (formError()) {
      <p class="alert alert-error" role="alert">{{ formError() }}</p>
    }
    <p class="visually-hidden" role="status">{{ announcement() }}</p>

    @if (searched()) {
      @if (capped()) {
        <p class="alert alert-warning">
          This surname is common: the search stopped before checking every order. Load more to keep
          searching, or add a date, a status or another term to narrow it.
        </p>
      }
      <div class="table-scroll">
        <table>
          <caption>
            Search results
          </caption>
          <thead>
            <tr>
              <th scope="col">Created (UTC)</th>
              <th scope="col">Order</th>
              <th scope="col">Order status</th>
              <th scope="col">Items</th>
            </tr>
          </thead>
          <tbody>
            @for (order of orders(); track order.orderId) {
              <tr>
                <td>{{ order.createdAt | date: 'yyyy-MM-dd HH:mm' : 'UTC' }}</td>
                <td>
                  <a class="mono" [routerLink]="['/orders', order.orderId]">{{ order.orderId }}</a>
                </td>
                <td><adm-status [value]="order.status" /></td>
                <td>
                  @for (item of order.items; track item.itemId) {
                    <ul class="meta-list">
                      <li><adm-status [value]="item.status" /></li>
                      @if (item.product) {
                        <li>{{ item.product }}</li>
                      }
                      @if (item.bookingReference) {
                        <li class="mono">{{ item.bookingReference }}</li>
                      }
                    </ul>
                  }
                </td>
              </tr>
            } @empty {
              @if (!loading()) {
                <tr>
                  <td colspan="4">
                    {{ nextCursor() ? 'No orders match so far.' : 'No orders match.' }}
                  </td>
                </tr>
              }
            }
          </tbody>
        </table>
      </div>
      @if (loading()) {
        <p>Searching…</p>
      } @else if (nextCursor()) {
        <button class="btn btn-outline" type="button" (click)="loadMore()">Load more</button>
      }
    }
  `,
  styles: `
    .order-search {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(14rem, 1fr));
      gap: var(--space-3) var(--space-4);
      align-items: start;
      margin-block-end: var(--space-4);
    }
    .field {
      display: grid;
      gap: var(--space-1);
    }
    .hint,
    .error {
      font-size: var(--text-xs);
    }
    .error {
      font-weight: 600;
    }
    .buttons {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-2);
      align-self: end;
    }
  `,
})
export class OrderSearch {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  protected readonly canSearchBySurname = inject(StaffSession).can('customers.read');
  protected readonly statuses = itemStatuses;
  protected readonly products = products;
  protected readonly maxDays = maxSearchDays;
  protected readonly messages = fieldMessages;
  protected readonly ids = Object.fromEntries(
    Object.keys(empty).map((key) => [key, `order-search-${key}-${++nextId}`]),
  ) as Record<keyof Criteria, string>;

  protected readonly form = signal<Criteria>({ ...empty });
  protected readonly invalid = signal<Set<Field>>(new Set());
  protected readonly formError = signal<string | null>(null);
  protected readonly announcement = signal('');
  protected readonly searched = signal(false);
  protected readonly loading = signal(false);
  protected readonly orders = signal<AdminOrderSummary[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly capped = signal(false);

  /** The criteria of the results on show, so "Load more" pages the same search. */
  private current: Criteria | null = null;
  private generation = 0;

  constructor() {
    this.route.queryParamMap
      .pipe(takeUntilDestroyed(inject(DestroyRef)))
      .subscribe((params) => this.run(fromParams(params)));
  }

  protected set(field: keyof Criteria, event: Event): void {
    const value = (event.target as HTMLInputElement | HTMLSelectElement).value;
    this.form.update((form) => ({ ...form, [field]: value }));
  }

  /** The search goes into the URL; the URL change runs it, so reload and back give the same results. */
  protected submit(event: Event): void {
    event.preventDefault();
    const criteria = this.trimmed(this.form());
    if (!this.check(criteria)) {
      return;
    }
    const inUrl = fromParams(this.route.snapshot.queryParamMap);
    if ((Object.keys(empty) as (keyof Criteria)[]).every((key) => inUrl[key] === criteria[key])) {
      this.run(criteria); // the same search again: the URL does not change, so run it here
      return;
    }
    const queryParams = Object.fromEntries(
      Object.entries(criteria).map(([key, value]) => [key, value || null]),
    );
    void this.router.navigate([], { relativeTo: this.route, queryParams });
  }

  protected clear(): void {
    this.form.set({ ...empty });
    this.invalid.set(new Set());
    this.formError.set(null);
    void this.router.navigate([], { relativeTo: this.route, queryParams: {} });
  }

  protected loadMore(): void {
    if (this.current && this.nextCursor()) {
      void this.search(this.current, this.nextCursor()!);
    }
  }

  private run(criteria: Criteria): void {
    this.form.set(criteria);
    ++this.generation; // an answer still on its way is for other criteria
    this.orders.set([]);
    this.nextCursor.set(null);
    this.capped.set(false);
    this.loading.set(false);
    this.searched.set(false);
    this.announcement.set('');
    if (!hasTerm(criteria, this.canSearchBySurname)) {
      return; // a fresh or cleared page: nothing to search
    }
    if (this.check(criteria)) {
      void this.search(criteria);
    }
  }

  private check(criteria: Criteria): boolean {
    const invalid = validate(criteria, this.canSearchBySurname);
    this.invalid.set(invalid);
    if (invalid.size > 0) {
      this.formError.set('Check the highlighted fields.');
      return false;
    }
    if (!hasTerm(criteria, this.canSearchBySurname)) {
      this.formError.set(searchProblems['search-criteria-required']);
      return false;
    }
    this.formError.set(null);
    return true;
  }

  private async search(criteria: Criteria, cursor?: string): Promise<void> {
    const generation = ++this.generation;
    this.current = criteria;
    this.searched.set(true);
    this.loading.set(true);
    this.announcement.set('Searching…');
    const params: SearchOrdersForOperations$Params = { limit: pageSize, cursor };
    for (const [key, value] of Object.entries(criteria) as [keyof Criteria, string][]) {
      if (value && (key !== 'surname' || this.canSearchBySurname)) {
        params[key] = value;
      }
    }
    try {
      const page = await this.api.invoke(searchOrdersForOperations, params);
      if (generation !== this.generation) {
        return; // a newer search replaced this one
      }
      this.orders.update((orders) => [...orders, ...page.orders]);
      this.nextCursor.set(page.nextCursor);
      this.capped.set(page.surnameMatchesCapped);
      const count = this.orders().length;
      this.announcement.set(
        count === 0
          ? 'No orders match.'
          : `${count}${page.nextCursor ? ' or more' : ''} order${count === 1 ? '' : 's'} found.`,
      );
    } catch (error) {
      if (generation === this.generation) {
        this.announcement.set('');
        this.formError.set(describeProblem(error, searchProblems));
      }
    } finally {
      if (generation === this.generation) {
        this.loading.set(false);
      }
    }
  }

  private trimmed(criteria: Criteria): Criteria {
    return Object.fromEntries(
      Object.entries(criteria).map(([key, value]) => [key, value.trim()]),
    ) as unknown as Criteria;
  }
}
