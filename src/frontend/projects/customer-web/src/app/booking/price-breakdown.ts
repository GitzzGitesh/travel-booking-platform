import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { PassengerFareResponse, PassengerType } from '@travel-booking/api-client';
import { formatMoney } from '../flights/flight-format';

/** An amount the server sent: a decimal string, compared but never computed with (ADR 0038). */
type Amount = { readonly amount: string; readonly currency: string };

/** Whether the server charged a service fee: shown only when it is more than zero. */
export function chargesServiceFee(fee: Amount | null | undefined): fee is Amount {
  return !!fee && Number(fee.amount) > 0;
}

const passengerNames: Record<PassengerType, readonly [string, string]> = {
  Adult: ['adult', 'adults'],
  Child: ['child', 'children'],
  Infant: ['infant', 'infants'],
};

/**
 * What the customer pays, line by line, exactly as the server priced it (ADR 0038): per passenger type the fare and
 * the taxes each, or the fare as one line, then our service fee (hidden when there is none), a promo code's discount and the total. Every
 * amount is the server's: nothing is added, multiplied or rounded here, only formatted. The net supplier price and our
 * markup are never sent to customers, so they cannot appear.
 */
@Component({
  selector: 'app-price-breakdown',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <dl class="breakdown tabular" [attr.aria-label]="label()">
      @for (line of passengerLines(); track $index) {
        <div class="line">
          <dt>{{ line.who }}</dt>
          <dd>{{ line.price }}</dd>
        </div>
      }
      @if (fare(); as fare) {
        <div class="line">
          <dt>{{ fareLabel() }}</dt>
          <dd>{{ formatMoney(fare) }}</dd>
        </div>
      }
      @if (fee(); as fee) {
        <div class="line">
          <dt>Service fee</dt>
          <dd>{{ formatMoney(fee) }}</dd>
        </div>
      }
      @if (discount(); as discount) {
        <div class="line">
          <dt>Discount{{ promoCode() ? ' (' + promoCode() + ')' : '' }}</dt>
          <dd>−{{ formatMoney(discount) }}</dd>
        </div>
      }
      <div class="line total">
        <dt>Total</dt>
        @for (amount of [formatMoney(total())]; track amount) {
          <dd class="sum">{{ amount }}</dd>
        }
      </div>
    </dl>
  `,
  styles: `
    .breakdown {
      display: grid;
      gap: var(--space-2);
      margin: 0;
      font-size: var(--text-sm);
      color: inherit;
    }
    .line {
      display: flex;
      align-items: baseline;
      gap: var(--space-2);
    }
    /* Dots lead from each line to its amount. */
    .line::after {
      content: '';
      order: 1;
      flex: 1;
      min-width: var(--space-4);
      border-block-end: 2px dotted var(--color-line-strong);
      opacity: 0.55;
      translate: 0 -3px;
    }
    dt,
    dd {
      margin: 0;
    }
    dd {
      order: 2;
      text-align: end;
      font-variant-numeric: tabular-nums;
    }
    /* A new total arrives rather than switching. */
    .sum {
      animation: sum-in var(--duration-modal) var(--ease-smooth);
    }
    @keyframes sum-in {
      from {
        opacity: 0;
        transform: translateY(6px);
      }
    }
    .total {
      padding-block-start: var(--space-2);
      border-block-start: 1px solid var(--color-hairline);
      font-weight: 700;
    }
  `,
})
export class PriceBreakdown {
  /** The customer total (the server's `totalPrice` or `priceBreakdown.total`). */
  readonly total = input.required<Amount>();
  /** Our service fee; no line when it is zero or absent. */
  readonly serviceFee = input<Amount | null | undefined>(null);
  /** A promo code's discount (ADR 0054), as the server states it: an amount taken off; no line without one. */
  readonly discount = input<Amount | null | undefined>(null);
  readonly promoCode = input<string | null | undefined>(null);
  /** The fare per passenger type, as the offer states it (each amount is per passenger). */
  readonly passengers = input<readonly PassengerFareResponse[] | null | undefined>(null);
  /** The fare as one amount (an order's `priceBreakdown.fare`), when there is no per-passenger breakdown. */
  readonly fareTotal = input<Amount | null | undefined>(null);
  /** "Fare" for flights, "Stay" for hotels. */
  readonly fareLabel = input('Fare');
  readonly label = input('Price breakdown');

  protected readonly formatMoney = formatMoney;
  protected readonly fee = computed(() => {
    const fee = this.serviceFee();
    return chargesServiceFee(fee) ? fee : null;
  });
  /** The single fare line, shown only without per-passenger lines (they would say the same twice). */
  protected readonly fare = computed(() =>
    this.passengerLines().length ? null : (this.fareTotal() ?? null),
  );
  protected readonly passengerLines = computed(() =>
    (this.passengers() ?? []).map((p) => {
      const [one, many] = passengerNames[p.type] ?? ['passenger', 'passengers'];
      const each = p.count === 1 ? '' : ' each';
      return {
        who: `${p.count} ${p.count === 1 ? one : many}`,
        price: `${formatMoney(p.baseFare)} + ${formatMoney(p.taxesAndFees)} taxes${each}`,
      };
    }),
  );
}
