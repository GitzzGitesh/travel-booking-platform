import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { formatMoney } from '../flights/flight-format';
import type { PriceChange } from '../shared/offer-search';
import { chargesServiceFee } from './price-breakdown';

/** A changed price in words, as the server states it: the total before and now, and our fee when there is one. */
@Component({
  selector: 'app-price-change',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let change = price();
    <p class="tabular">
      Was <s>{{ formatMoney(change.previous) }}</s>, now
      <strong>{{ formatMoney(change.next) }}</strong> in total.
    </p>
    @if (chargesServiceFee(change.nextFee) || chargesServiceFee(change.previousFee)) {
      <p class="tabular">
        Service fee
        @if (change.previousFee; as previousFee) {
          was <s>{{ formatMoney(previousFee) }}</s>,
        }
        now <strong>{{ change.nextFee ? formatMoney(change.nextFee) : 'none' }}</strong>, included
        in the total.
      </p>
    }
  `,
  styles: `
    :host {
      display: contents;
    }
  `,
})
export class PriceChangeText {
  readonly price = input.required<PriceChange>();

  protected readonly formatMoney = formatMoney;
  protected readonly chargesServiceFee = chargesServiceFee;
}
