import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  inject,
  input,
  model,
  output,
  signal,
  viewChild,
} from '@angular/core';
import {
  Api,
  applyPromoCode,
  removePromoCode,
  type OrderResponse,
} from '@travel-booking/api-client';
import { CustomerSession } from '../customer-session';

const lockedText = 'Payment has started, so the promo code cannot be changed.';

/** Why the server refused a code. "Invalid" is one answer for every code that is not usable, so nothing can be guessed. */
const rejections: Record<string, string> = {
  Invalid: 'This code isn’t valid.',
  ProductNotCovered: 'This code is not for this kind of booking.',
  CurrencyNotCovered: 'This code does not work in this booking’s currency.',
  MinimumSpendNotMet: 'This booking is below the code’s minimum spend.',
  CoversWholePrice: 'This code cannot be used on a booking this small.',
  AlreadyUsed: 'You have already used this code.',
};

/**
 * A promo code on an unpaid booking (ADR 0054): apply one, or remove it. Only the code is sent; the server works out the
 * discount and answers with the order and its new total. It sits inside the payment form, so Enter in the field applies
 * the code and never pays.
 */
@Component({
  selector: 'app-promo-code',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (locked()) {
      <p class="note">{{ lockedText }}</p>
    } @else if (code(); as code) {
      <p class="applied">
        <span
          >Promo code <strong>{{ code }}</strong> applied</span
        >
        <button
          #remove
          type="button"
          class="btn btn-ghost"
          [attr.aria-label]="'Remove promo code ' + code"
          [disabled]="disabled() || working()"
          (click)="removeCode()"
        >
          {{ working() ? 'Removing…' : 'Remove' }}
        </button>
      </p>
    } @else {
      <details [open]="open()" (toggle)="open.set($any($event.target).open)">
        <summary #summary>
          <svg class="icon" viewBox="0 0 24 24" aria-hidden="true">
            <path
              d="M12.6 2.6A2 2 0 0 0 11.2 2H4a2 2 0 0 0-2 2v7.2a2 2 0 0 0 .6 1.4l8.7 8.7a2.4 2.4 0 0 0 3.4 0l6.6-6.6a2.4 2.4 0 0 0 0-3.4zM7.5 7.5h.01"
            />
          </svg>
          Have a promo code?
        </summary>
        <div class="entry">
          <label>
            <span class="field-label">Promo code</span>
            <input
              class="field-input"
              name="promoCode"
              autocomplete="off"
              autocapitalize="characters"
              spellcheck="false"
              maxlength="20"
              [value]="typed()"
              [disabled]="disabled() || working()"
              [attr.aria-invalid]="!!error()"
              [attr.aria-describedby]="error() ? 'promo-error' : null"
              (input)="typed.set($any($event.target).value)"
              (keydown.enter)="$event.preventDefault(); apply()"
            />
          </label>
          <button
            type="button"
            class="btn btn-dark"
            [disabled]="disabled() || working()"
            (click)="apply()"
          >
            {{ working() ? 'Applying…' : 'Apply' }}
          </button>
        </div>
      </details>
    }
    @if (error(); as error) {
      <p class="field-error" id="promo-error" role="alert">{{ error }}</p>
    }
  `,
  styles: `
    :host {
      display: grid;
      gap: var(--space-2);
    }
    summary {
      width: fit-content;
      padding-block: var(--space-2);
      font-weight: 600;
      color: var(--color-accent-text);
      cursor: pointer;
    }
    summary .icon {
      vertical-align: -0.2em;
      margin-inline: var(--space-1);
    }
    details[open] .entry {
      animation: promo-in var(--duration-modal) var(--ease-smooth);
    }
    @keyframes promo-in {
      from {
        opacity: 0;
        transform: translateY(-8px);
      }
    }
    .entry {
      display: flex;
      flex-wrap: wrap;
      align-items: end;
      gap: var(--space-3);
      padding-block-start: var(--space-2);
    }
    .entry label {
      flex: 1 1 12rem;
      max-width: 20rem;
    }
    .entry input {
      text-transform: uppercase;
    }
    .applied {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: var(--space-2) var(--space-3);
      margin: 0;
      overflow-wrap: anywhere;
    }
    .note {
      margin: 0;
      font-size: var(--text-sm);
      color: var(--color-muted);
    }
  `,
})
export class PromoCode {
  private readonly api = inject(Api);
  private readonly session = inject(CustomerSession);
  private readonly injector = inject(Injector);
  private readonly removeButton = viewChild<ElementRef<HTMLElement>>('remove');
  private readonly summary = viewChild<ElementRef<HTMLElement>>('summary');

  readonly orderId = input.required<string>();
  /** The code on the order, as the server states it. */
  readonly code = input<string | null | undefined>(null);
  /** A payment attempt is under way: the total must not change under it. */
  readonly locked = model(false);
  /** The page is busy with something else (paying). */
  readonly disabled = input(false);
  /** True while a code is being applied or removed: the page holds payment back meanwhile. */
  readonly working = model(false);
  /** The order with its new total, from the server. */
  readonly changed = output<OrderResponse>();

  protected readonly lockedText = lockedText;
  protected readonly open = signal(false);
  protected readonly typed = signal('');
  protected readonly error = signal<string | null>(null);

  protected async apply(): Promise<void> {
    const code = this.typed().trim();
    if (!code) {
      this.error.set('Enter a promo code.');
      return;
    }
    await this.send(async () => {
      const order = await this.api.invoke(applyPromoCode, {
        orderId: this.orderId(),
        body: { code },
      });
      this.typed.set('');
      return order;
    });
  }

  protected async removeCode(): Promise<void> {
    await this.send(() => this.api.invoke(removePromoCode, { orderId: this.orderId() }));
  }

  private async send(request: () => Promise<OrderResponse>): Promise<void> {
    if (this.working() || this.disabled()) {
      return;
    }
    this.working.set(true);
    this.error.set(null);
    try {
      this.changed.emit(await request());
      // The control that was used is gone: keep the keyboard where the customer was.
      afterNextRender(() => (this.removeButton() ?? this.summary())?.nativeElement.focus(), {
        injector: this.injector,
      });
    } catch (error) {
      this.error.set(this.describe(error));
    } finally {
      this.working.set(false);
    }
  }

  private describe(error: unknown): string | null {
    const again = 'We could not update your promo code. Please try again.';
    if (!(error instanceof HttpErrorResponse)) {
      return again;
    }
    if (error.status === 401) {
      this.session.markSignedOut(); // the page shows its signed-out state
      return null;
    }
    const problem = error.error as { type?: string; reason?: string } | null;
    if (error.status === 400) {
      return rejections['Invalid']; // not even the form of a code
    }
    switch (problem?.type) {
      case 'promo-code-rejected':
        return rejections[problem.reason ?? ''] ?? rejections['Invalid'];
      case 'payment-started':
        this.locked.set(true);
        return null;
      case 'order-not-awaiting-payment':
        return 'This booking can no longer be changed. Reload the page to see where it stands.';
      default:
        return error.status === 429 ? 'Too many tries. Wait a minute and try again.' : again;
    }
  }
}
