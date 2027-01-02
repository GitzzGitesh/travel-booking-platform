import { ChangeDetectionStrategy, Component, effect, inject, input, signal } from '@angular/core';
import {
  Api,
  getWallet,
  type MoneyResponse,
  type WalletResponse,
} from '@travel-booking/api-client';
import { formatMoney } from '../flights/flight-format';
import { Icon } from '../ui/icon';

/**
 * "Use my wallet" at payment (ADR 0062): how the server would share this total between the wallet and the card. A
 * preview: nothing of it is sent with the payment, and it says so. Not shown where wallets are not offered.
 */
@Component({
  selector: 'app-wallet-share',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  template: `
    @if (wallet(); as wallet) {
      @if (wallet.available && wallet.balance && wallet.share; as share) {
        <div class="card wallet">
          <label class="checkbox">
            <input type="checkbox" [checked]="use()" (change)="use.set(!use())" />
            <app-icon name="wallet" />
            <span
              >Use my wallet <small>{{ formatMoney(wallet.balance) }} available</small></span
            >
          </label>
          @if (use()) {
            <dl>
              <div>
                <dt>From your wallet</dt>
                <dd>{{ formatMoney(share.fromWallet) }}</dd>
              </div>
              <div>
                <dt>Left for your card</dt>
                <dd>{{ formatMoney(share.fromCard) }}</dd>
              </div>
            </dl>
            <p class="alert alert-info" role="status">
              Preview only: the wallet cannot pay yet. Your card pays the full
              {{ formatMoney(total()) }}.
            </p>
          }
        </div>
      }
    }
  `,
  styles: `
    .wallet {
      display: grid;
      gap: var(--space-3);
      padding: var(--space-4) var(--space-5);
    }
    label {
      font-weight: 600;
    }
    small {
      display: block;
      color: var(--color-muted);
      font-weight: 400;
    }
    dl {
      display: grid;
      gap: var(--space-2);
      margin: 0;
    }
    dl div {
      display: flex;
      justify-content: space-between;
    }
    dd {
      margin: 0;
      font-weight: 600;
      font-variant-numeric: tabular-nums;
    }
  `,
})
export class WalletShare {
  private readonly api = inject(Api);
  protected readonly formatMoney = formatMoney;
  readonly total = input.required<MoneyResponse>();
  protected readonly wallet = signal<WalletResponse | null>(null);
  protected readonly use = signal(false);

  private readonly read = effect(async (onCleanup) => {
    const { amount, currency } = this.total();
    let current = true;
    onCleanup(() => (current = false));
    // Without an answer there is no wallet here: paying by card never waits for it.
    const wallet = await this.api.invoke(getWallet, { total: amount, currency }).catch(() => null);
    if (current) {
      this.wallet.set(wallet);
    }
  });
}
