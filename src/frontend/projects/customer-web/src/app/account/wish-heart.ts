import { ChangeDetectionStrategy, Component, computed, effect, inject, input } from '@angular/core';
import { Router } from '@angular/router';
import { CustomerSession } from '../customer-session';
import { Wishlist, type WishEntry } from './wishlist';

/** The heart on a result: keeps it on the customer's wishlist, or takes it off. Signed out, it opens the sign-in. */
@Component({
  selector: 'app-wish-heart',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <button
      type="button"
      [attr.aria-pressed]="saved()"
      [attr.aria-label]="'Save ' + entry().title + ', ' + entry().detail + ' to your wishlist'"
      (click)="toggle()"
    >
      <svg viewBox="0 0 24 24" aria-hidden="true">
        <path
          d="M12 20.5S3.5 15.6 3.5 9.3A4.8 4.8 0 0 1 12 6.4a4.8 4.8 0 0 1 8.5 2.9c0 6.3-8.5 11.2-8.5 11.2z"
        />
      </svg>
    </button>
  `,
  styles: `
    button {
      display: grid;
      place-items: center;
      width: 44px;
      height: 44px;
      padding: 0;
      border: 0;
      border-radius: 50%;
      background: none;
      color: var(--color-muted);
      cursor: pointer;
      transition:
        background-color var(--duration-quick) var(--ease-out),
        scale var(--duration-quick) var(--ease-out);
    }
    button:hover {
      background: #fff4ec;
      color: var(--color-accent-text);
    }
    button:active {
      scale: 0.9;
    }
    svg {
      width: 24px;
      height: 24px;
      fill: rgb(242 96 12 / 0.12);
      stroke: currentColor;
      stroke-width: 1.75;
      stroke-linejoin: round;
    }
    [aria-pressed='true'] {
      color: var(--color-accent-text);
    }
    [aria-pressed='true'] svg {
      fill: var(--color-brand);
    }
  `,
})
export class WishHeart {
  private readonly wishlist = inject(Wishlist);
  private readonly session = inject(CustomerSession);
  private readonly router = inject(Router);

  readonly entry = input.required<WishEntry>();
  protected readonly saved = computed(() => this.wishlist.has(this.entry()));

  private readonly read = effect(() => {
    if (this.session.signedIn()) {
      void this.wishlist.load();
    }
  });

  protected toggle(): void {
    if (this.session.signedIn()) {
      void this.wishlist.toggle(this.entry());
    } else {
      this.session.openSignIn(this.router.url);
    }
  }
}
