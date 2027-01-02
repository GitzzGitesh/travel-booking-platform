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
  listPromoOffers,
  removePromoCode,
  type OrderAmountResponse,
  type OrderResponse,
  type PromoOfferResponse,
} from '@travel-booking/api-client';
import { CustomerSession } from '../customer-session';
import { formatMoney, instantDate } from '../flights/flight-format';
import { problemBody } from '../shared/problems';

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
 * discount and answers with the order and its new total. The coupons listed are only those staff chose to show, already
 * checked by the server against this booking (ADR 0058); the amounts are its own.
 */
@Component({
  selector: 'app-promo-code',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './promo-code.html',
  styleUrl: './promo-code.css',
})
export class PromoCode {
  private readonly api = inject(Api);
  private readonly session = inject(CustomerSession);
  private readonly injector = inject(Injector);
  private readonly removeButton = viewChild<ElementRef<HTMLElement>>('remove');
  private readonly field = viewChild<ElementRef<HTMLElement>>('field');

  readonly orderId = input.required<string>();
  /** The code on the order, as the server states it. */
  readonly code = input<string | null | undefined>(null);
  /** What the code takes off, as the server states it. */
  readonly discount = input<OrderAmountResponse | null | undefined>(null);
  /** A payment attempt is under way: the total must not change under it. */
  readonly locked = model(false);
  /** The page is busy with something else (paying). */
  readonly disabled = input(false);
  /** True while a code is being applied or removed: the page holds payment back meanwhile. */
  readonly working = model(false);
  /** The order with its new total, from the server. */
  readonly changed = output<OrderResponse>();

  protected readonly lockedText = lockedText;
  protected readonly formatMoney = formatMoney;
  protected readonly instantDate = instantDate;
  /** The coupons listed for this booking: read when the customer opens the list, and again each time. */
  protected readonly offers = signal<readonly PromoOfferResponse[] | 'loading' | 'failed' | null>(
    null,
  );
  protected readonly typed = signal('');
  protected readonly error = signal<string | null>(null);

  protected async toggleOffers(): Promise<void> {
    if (this.offers()) {
      this.offers.set(null);
      return;
    }
    this.offers.set('loading');
    try {
      const { offers } = await this.api.invoke(listPromoOffers, { orderId: this.orderId() });
      this.offers.set(offers);
    } catch (error) {
      this.offers.set('failed');
      if (error instanceof HttpErrorResponse && error.status === 401) {
        this.session.markSignedOut();
      }
    }
  }

  /** "10% off", or nothing for a fixed amount (the saving says it all). */
  protected percentText(offer: PromoOfferResponse): string | null {
    return offer.percent ? `${Number(offer.percent)}% off` : null;
  }

  protected async apply(code = this.typed().trim()): Promise<void> {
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
      this.offers.set(null);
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
      afterNextRender(() => (this.removeButton() ?? this.field())?.nativeElement.focus(), {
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
    const problem = problemBody<{ type?: string; reason?: string }>(error);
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
