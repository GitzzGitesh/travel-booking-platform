import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { Api, getWallet, type WalletResponse } from '@travel-booking/api-client';
import { formatMoney, instantDate } from '../flights/flight-format';
import { closeOnBackdropClick, openSheet } from '../ui/dialog';
import { EmptyScene } from '../ui/empty-scene';
import { Icon, type IconName } from '../ui/icon';
import { AccountShell } from './account-shell';

/**
 * The wallet (ADR 0062): its balance and every entry, from the server. Example data in development; in production the
 * server says it is not offered, and the page says so. Adding money waits for a payment provider.
 */
@Component({
  selector: 'app-wallet-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AccountShell, EmptyScene, Icon],
  template: `
    <app-account-shell
      heading="Wallet"
      invitation="Sign in to see your wallet."
      [state]="state()"
      (retry)="load()"
    >
      @if (wallet()?.available && wallet()?.balance; as balance) {
        <p class="alert alert-info">
          This is a preview with example amounts. It holds no real money.
        </p>
        <section class="pass card arrive" aria-labelledby="balance-heading">
          <div>
            <h2 id="balance-heading">Your balance</h2>
            <p class="amount">{{ formatMoney(balance) }}</p>
          </div>
          <button type="button" class="btn add" aria-haspopup="dialog" (click)="openAdd()">
            Add money
          </button>
        </section>
        <section class="card ledger" aria-labelledby="ledger-heading">
          <h2 id="ledger-heading" class="titled">
            <span class="tile-icon"><app-icon name="receipt" /></span>Transactions
          </h2>
          <div class="filters" role="group" aria-label="Show">
            @for (option of kinds; track option.value) {
              <button
                type="button"
                [attr.aria-pressed]="kind() === option.value"
                (click)="kind.set(option.value)"
              >
                {{ option.label }}
              </button>
            }
          </div>
          <ul>
            @for (entry of wallet()!.entries; track entry.entryId) {
              @if (kind() === 'All' || kind() === entry.kind) {
                <li>
                  <span class="tile-icon"><app-icon [name]="icon(entry.kind)" /></span>
                  <span class="what"
                    ><strong>{{ entry.text }}</strong
                    ><small>{{ label(entry.kind) }}, {{ instantDate(entry.at) }}</small></span
                  >
                  <span class="sum" [class.in]="!entry.amount.amount.startsWith('-')"
                    >{{ entry.amount.amount.startsWith('-') ? '' : '+'
                    }}{{ formatMoney(entry.amount) }}</span
                  >
                </li>
              }
            }
          </ul>
        </section>
      } @else {
        <div class="card empty-state arrive">
          <app-empty-scene />
          <p class="quote">The wallet is not open yet.</p>
          <p>You pay for your trips by card. Refunds go back to the card you paid with.</p>
        </div>
      }
    </app-account-shell>

    <dialog
      #add
      class="modal-sheet centred"
      aria-labelledby="add-money-heading"
      (click)="closeOnBackdropClick($event)"
    >
      <div class="sheet-head">
        <h2 id="add-money-heading">Add money</h2>
      </div>
      <div class="sheet-body add-body">
        <fieldset>
          <legend class="field-label">Amount ({{ wallet()?.balance?.currency }})</legend>
          @for (amount of ['50', '100', '200', '500']; track amount) {
            <label
              ><input
                type="radio"
                name="top-up"
                [value]="amount"
                [checked]="amount === chosen()"
                (change)="chosen.set(amount)"
              />{{ amount }}</label
            >
          }
        </fieldset>
        <p class="alert alert-info">
          You cannot add money yet. It starts once our payment partner is connected.
        </p>
      </div>
      <div class="sheet-foot">
        <button type="button" class="btn btn-ghost" (click)="add.close()">Close</button>
        <button type="button" class="btn btn-primary" disabled>Add {{ chosen() }}</button>
      </div>
    </dialog>
  `,
  styles: `
    /* The balance as a boarding pass: a perforation before the action. */
    .pass {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-4);
      padding: var(--space-5) var(--space-6);
      border: 0;
      background: linear-gradient(110deg, #b0420a, #c94d08);
      color: #fff;
    }
    .pass h2 {
      font-size: var(--text-base);
      font-weight: 600;
    }
    .amount {
      font-size: 2rem;
      font-weight: 800;
      font-variant-numeric: tabular-nums;
    }
    .add {
      background: #fff;
      color: #9a3a08;
    }
    .ledger {
      display: grid;
      gap: var(--space-4);
      padding: var(--space-5);
    }
    .filters,
    fieldset {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-2);
      margin: 0;
      padding: 0;
      border: 0;
    }
    legend {
      margin-block-end: var(--space-2);
    }
    .filters button,
    fieldset label {
      display: inline-flex;
      align-items: center;
      gap: var(--space-2);
      min-height: 40px;
      padding-inline: var(--space-4);
      border: 1px solid var(--color-line-strong);
      border-radius: 20px;
      background: var(--color-surface);
      color: var(--color-ink);
      font-weight: 600;
      cursor: pointer;
    }
    .filters [aria-pressed='true'],
    fieldset label:has(:checked) {
      border-color: var(--color-brand);
      background: var(--color-brand-soft);
      color: var(--color-accent-text);
    }
    ul {
      margin: 0;
      padding: 0;
      list-style: none;
    }
    li {
      display: grid;
      grid-template-columns: auto minmax(0, 1fr) auto;
      align-items: center;
      gap: var(--space-3);
      padding-block: var(--space-3);
    }
    li + li {
      border-block-start: 1px solid var(--color-hairline);
    }
    .what {
      display: grid;
    }
    small {
      color: var(--color-muted);
    }
    .sum {
      font-weight: 700;
      font-variant-numeric: tabular-nums;
    }
    .in {
      color: var(--color-success, #1a6b3c);
    }
    .add-body {
      display: grid;
      gap: var(--space-4);
    }
  `,
})
export class WalletPage {
  private readonly api = inject(Api);
  private readonly sheet = viewChild.required<ElementRef<HTMLDialogElement>>('add');
  protected readonly closeOnBackdropClick = closeOnBackdropClick;
  protected readonly formatMoney = formatMoney;
  protected readonly instantDate = instantDate;

  protected readonly state = signal<'loading' | 'error' | 'ready'>('loading');
  protected readonly wallet = signal<WalletResponse | null>(null);
  protected readonly chosen = signal('100');
  protected readonly kind = signal('All');
  protected readonly kinds = [
    { value: 'All', label: 'All' },
    { value: 'Credit', label: 'Money in' },
    { value: 'Debit', label: 'Spent' },
    { value: 'Refund', label: 'Refunds' },
    { value: 'Promo', label: 'Promotions' },
  ];

  protected label(kind: string): string {
    return (
      { Credit: 'Money in', Debit: 'Spent', Refund: 'Refund', Promo: 'Promotion' }[kind] ?? kind
    );
  }

  protected icon(kind: string): IconName {
    const icons: Record<string, IconName> = {
      Debit: 'suitcase',
      Refund: 'receipt',
      Promo: 'ticket',
    };
    return icons[kind] ?? 'wallet';
  }

  protected openAdd(): void {
    openSheet(this.sheet().nativeElement);
  }

  protected async load(): Promise<void> {
    this.state.set('loading');
    try {
      this.wallet.set(await this.api.invoke(getWallet, {}));
      this.state.set('ready');
    } catch {
      this.state.set('error');
    }
  }
}
