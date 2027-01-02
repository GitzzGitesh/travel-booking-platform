import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { formatMoney } from '../../flights/flight-format';
import { AddOnsStore } from './add-ons-store';

/**
 * The chosen extras under the fare: one line per kind and their subtotal, all the server's amounts. Apart from the total,
 * because extras are not charged yet (ADR 0061).
 */
@Component({
  selector: 'app-add-ons-summary',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div aria-live="polite" [attr.aria-busy]="store.pricing()">
      @if (store.quote(); as quote) {
        <dl class="tabular" aria-label="Add-ons" [class.pricing]="store.pricing()">
          @for (line of lines(); track line.label) {
            <div>
              <dt>{{ line.label }}</dt>
              <dd>{{ line.amount }}</dd>
            </div>
          }
          <div class="sum">
            <dt>Add-ons subtotal</dt>
            <dd>{{ formatMoney(quote.total) }}</dd>
          </div>
        </dl>
        <p>Not booked or charged yet, and not in the total above.</p>
      } @else if (store.pricing()) {
        <p>Pricing your add-ons…</p>
      }
      @if (store.quoteFailed()) {
        <p class="failed">We could not price your add-ons. You can still pay for your flight.</p>
        <button type="button" class="btn btn-ghost btn-sm" (click)="store.retryQuote()">
          Try again
        </button>
      }
    </div>
  `,
  styles: `
    dl {
      display: grid;
      gap: var(--space-2);
      margin: 0;
      padding: var(--space-3) var(--space-4);
      border: 1px dashed var(--color-brand-line);
      border-radius: var(--radius-field);
      background: var(--color-surface);
      font-size: var(--text-sm);
      transition: opacity var(--duration-quick) var(--ease-out);
    }
    .pricing {
      opacity: 0.6;
    }
    dl div {
      display: flex;
      justify-content: space-between;
      gap: var(--space-3);
    }
    dt {
      color: var(--color-label);
    }
    dd {
      margin: 0;
      text-align: end;
    }
    .sum {
      padding-block-start: var(--space-2);
      border-block-start: 1px solid var(--color-hairline);
    }
    .sum :is(dt, dd) {
      font-weight: 700;
      color: var(--color-ink);
    }
    p {
      margin-block-start: var(--space-2);
      font-size: var(--text-footnote);
      color: var(--color-label);
    }
  `,
})
export class AddOnsSummary {
  protected readonly store = inject(AddOnsStore);
  protected readonly formatMoney = formatMoney;
  protected readonly lines = computed(() => {
    const quote = this.store.quote();
    if (!quote) {
      return [];
    }
    return [
      { label: count(this.store.seatCount(), 'seat'), amount: quote.seats },
      { label: count(this.store.mealCount(), 'meal'), amount: quote.meals },
      { label: count(this.store.bagCount(), 'extra bag'), amount: quote.bags },
      { label: this.store.insurance() ? 'Travel insurance' : '', amount: quote.insurance },
    ]
      .filter((line) => line.label)
      .map((line) => ({
        label: line.label,
        amount: Number(line.amount.amount) === 0 ? 'Included' : formatMoney(line.amount),
      }));
  });
}

/** "2 seats", or nothing for none. */
export function count(n: number, what: string): string {
  return n ? `${n} ${what}${n === 1 ? '' : 's'}` : '';
}
