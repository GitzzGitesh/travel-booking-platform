import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import {
  Api,
  savePriceAlert,
  searchFlightDateFares,
  type FlightSearchRequest,
  type MoneyResponse,
} from '@travel-booking/api-client';
import { CustomerSession } from '../customer-session';
import { formatMoney, localDate } from '../flights/flight-format';
import { problemType } from '../shared/problems';
import { closeOnBackdropClick, openSheet } from '../ui/dialog';
import { Icon } from '../ui/icon';

/** Today's lowest price for one adult on a route and its dates; null when it is not known. An indication (ADR 0056). */
export async function lowestToday(
  api: Api,
  route: Pick<FlightSearchRequest, 'origin' | 'destination' | 'departureDate' | 'returnDate'>,
): Promise<MoneyResponse | null> {
  const { dates } = await api.invoke(searchFlightDateFares, {
    body: {
      origin: route.origin,
      destination: route.destination,
      departureDate: route.departureDate,
      returnDate: route.returnDate ?? null,
      adults: 1,
      children: 0,
      infants: 0,
      cabin: 'Economy',
    },
  });
  return dates.find((date) => date.departureDate === route.departureDate)?.fromPrice ?? null;
}

/** "Price alert" on the results (ADR 0062): the customer names the price they wait for on this route and these dates. */
@Component({
  selector: 'app-price-alert-button',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, ReactiveFormsModule, RouterLink],
  template: `
    <button type="button" class="btn btn-outline btn-sm" aria-haspopup="dialog" (click)="open()">
      <app-icon name="bell" />Set a price alert
    </button>
    <dialog
      #sheet
      class="modal-sheet centred"
      aria-labelledby="price-alert-heading"
      (click)="closeOnBackdropClick($event)"
    >
      <form (submit)="$event.preventDefault(); save()" novalidate>
        <div class="sheet-head">
          <h2 id="price-alert-heading">Price alert</h2>
          <button type="button" class="icon-btn" (click)="sheet.close()">
            <svg class="icon" viewBox="0 0 24 24" aria-hidden="true">
              <path d="M6 6l12 12M18 6 6 18" />
            </svg>
            <span class="visually-hidden">Close</span>
          </button>
        </div>
        <div class="sheet-body">
          <p>
            <strong>{{ query().origin }} to {{ query().destination }}</strong
            >, {{ localDate(query().departureDate!)
            }}{{ query().returnDate ? ' – ' + localDate(query().returnDate!) : '' }}
          </p>
          <div aria-live="polite">
            @switch (state()) {
              @case ('loading') {
                <p>Looking up today’s lowest price…</p>
              }
              @case ('unknown') {
                <p class="alert alert-info">
                  We do not know the lowest price for these dates, so an alert cannot be set.
                </p>
              }
              @case ('saved') {
                <p class="alert alert-info">
                  <span
                    >Your alert is set. We compare the price each time you open
                    <a routerLink="/account/price-alerts" (click)="sheet.close()"
                      >your price alerts</a
                    >.
                  </span>
                </p>
              }
              @default {
                @if (lowest(); as lowest) {
                  <p>Lowest today for one adult: {{ formatMoney(lowest) }}.</p>
                  <label class="field">
                    <span class="field-label">Tell me at or below ({{ lowest.currency }})</span>
                    <input
                      class="field-input"
                      inputmode="decimal"
                      autocomplete="off"
                      [formControl]="target"
                      [attr.aria-invalid]="target.invalid && target.touched"
                      aria-describedby="price-alert-how"
                    />
                  </label>
                }
              }
            }
            @if (error(); as error) {
              <p class="alert alert-error" role="alert">{{ error }}</p>
            }
          </div>
          <p id="price-alert-how" class="how">
            We check when you open your alerts. We do not send alert emails yet.
          </p>
        </div>
        <div class="sheet-foot">
          <button type="button" class="btn btn-ghost" (click)="sheet.close()">Close</button>
          @if (state() === 'ready') {
            <button type="submit" class="btn btn-primary" [disabled]="busy()">
              {{ busy() ? 'Saving…' : 'Set the alert' }}
            </button>
          }
        </div>
      </form>
    </dialog>
  `,
  styles: `
    button app-icon {
      font-size: 1rem;
    }
    .sheet-body,
    .sheet-body > div {
      display: grid;
      gap: var(--space-4);
    }
    .field {
      display: grid;
      gap: var(--space-2);
    }
    .how {
      color: var(--color-muted);
      font-size: var(--text-footnote);
    }
  `,
})
export class PriceAlertButton {
  private readonly api = inject(Api);
  private readonly session = inject(CustomerSession);
  private readonly router = inject(Router);
  private readonly sheet = viewChild.required<ElementRef<HTMLDialogElement>>('sheet');
  protected readonly closeOnBackdropClick = closeOnBackdropClick;
  protected readonly formatMoney = formatMoney;
  protected readonly localDate = localDate;

  readonly query = input.required<FlightSearchRequest>();

  protected readonly state = signal<'loading' | 'unknown' | 'ready' | 'saved'>('loading');
  protected readonly lowest = signal<MoneyResponse | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly target = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required, Validators.pattern(/^(?=.*[1-9])\d{1,12}([.,]\d{1,4})?$/)],
  });

  protected async open(): Promise<void> {
    if (!this.session.signedIn()) {
      this.session.openSignIn(this.router.url);
      return;
    }
    this.error.set(null);
    this.state.set('loading');
    openSheet(this.sheet().nativeElement);
    try {
      const lowest = await lowestToday(this.api, this.query());
      this.lowest.set(lowest);
      this.target.reset(lowest?.amount ?? '');
      this.state.set(lowest ? 'ready' : 'unknown');
    } catch {
      this.state.set('unknown');
    }
  }

  protected async save(): Promise<void> {
    const lowest = this.lowest();
    if (!lowest || this.busy()) {
      return;
    }
    this.target.markAsTouched();
    if (this.target.invalid) {
      this.error.set('Enter a price above zero, such as 350.');
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    const query = this.query();
    try {
      await this.api.invoke(savePriceAlert, {
        alertId: crypto.randomUUID(),
        body: {
          origin: query.origin,
          destination: query.destination,
          departureDate: query.departureDate,
          returnDate: query.returnDate ?? null,
          startAmount: lowest.amount,
          targetAmount: this.target.value.replace(',', '.'),
          currency: lowest.currency,
        },
      });
      this.state.set('saved');
    } catch (error) {
      this.error.set(
        problemType(error) === 'account-list-limit'
          ? 'You have the most alerts allowed. Remove one to add another.'
          : 'We could not set the alert. Please try again.',
      );
    } finally {
      this.busy.set(false);
    }
  }
}
