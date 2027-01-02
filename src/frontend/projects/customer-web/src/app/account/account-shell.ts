import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  afterNextRender,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { Meta } from '@angular/platform-browser';
import { Router, RouterLink, RouterLinkActive } from '@angular/router';
import { CustomerSession } from '../customer-session';
import { EmptyScene } from '../ui/empty-scene';
import { Icon, type IconName } from '../ui/icon';
import { PageBand } from '../ui/page-band';

/** The account's pages, as one row of links. */
@Component({
  selector: 'app-account-nav',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, RouterLink, RouterLinkActive],
  template: `
    <nav class="card" aria-label="Account pages">
      <ul>
        @for (page of pages; track page.path) {
          <li>
            <a
              [routerLink]="page.path"
              routerLinkActive="here"
              [routerLinkActiveOptions]="{ exact: true }"
              ariaCurrentWhenActive="page"
              ><app-icon [name]="page.icon" />{{ page.label }}</a
            >
          </li>
        }
      </ul>
    </nav>
  `,
  styles: `
    :host {
      display: block;
      min-width: 0;
    }
    ul {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(6.5rem, 1fr));
      gap: var(--space-1);
      margin: 0;
      padding: var(--space-2);
      list-style: none;
    }
    a {
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: 2px;
      min-height: 56px;
      border-radius: var(--radius-md);
      color: var(--color-muted);
      font-size: var(--text-footnote);
      font-weight: 600;
      text-align: center;
      text-decoration: none;
      transition: background-color var(--duration-quick) var(--ease-out);
    }
    a:hover {
      background: #fff4ec;
      color: var(--color-accent-text);
    }
    .here {
      background: var(--color-brand-soft);
      color: var(--color-accent-text);
    }
  `,
})
export class AccountNav {
  protected readonly pages: readonly { path: string; label: string; icon: IconName }[] = [
    { path: '/account', label: 'My details', icon: 'user' },
    { path: '/trips', label: 'My trips', icon: 'suitcase' },
    { path: '/account/wishlist', label: 'Wishlist', icon: 'heart' },
    { path: '/account/price-alerts', label: 'Price alerts', icon: 'chart' },
    { path: '/account/wallet', label: 'Wallet', icon: 'wallet' },
    { path: '/account/notifications', label: 'Notifications', icon: 'bell' },
  ];
}

/**
 * The frame of an account page: its band, the account's links, and the words for loading, signed out and failed. Its
 * content shows once the page says it is ready. Client-rendered (ADR 0009) and kept out of search engines.
 */
@Component({
  selector: 'app-account-shell',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AccountNav, EmptyScene, PageBand],
  template: `
    <app-page-band [heading]="heading()" [crumbs]="[{ label: 'My account', path: '/account' }]" />
    <div class="page shell">
      <app-account-nav />
      @switch (shown()) {
        @case ('signed-out') {
          <div class="card empty-state arrive">
            <app-empty-scene />
            <p class="quote">{{ invitation() }}</p>
            <button type="button" class="btn btn-primary" (click)="signIn()">Sign in</button>
          </div>
        }
        @case ('error') {
          <div class="alert alert-error" role="alert">
            <p>We could not load this page. Please try again.</p>
            <button type="button" class="btn btn-outline btn-sm" (click)="retry.emit()">
              Try again
            </button>
          </div>
        }
        @case ('loading') {
          <p role="status">Loading…</p>
          <div class="card waiting" aria-hidden="true">
            <span class="skeleton"></span><span class="skeleton"></span>
          </div>
        }
        @default {
          <ng-content />
        }
      }
    </div>
  `,
  styles: `
    .shell {
      display: grid;
      gap: var(--space-5);
      padding-block-end: var(--space-8);
    }
    .waiting {
      display: grid;
      gap: var(--space-3);
      padding: var(--space-5);
    }
    .waiting .skeleton {
      height: 16px;
    }
    .waiting .skeleton:first-child {
      width: 40%;
    }
  `,
})
export class AccountShell {
  private readonly session = inject(CustomerSession);
  private readonly router = inject(Router);

  readonly heading = input.required<string>();
  /** Said above the sign-in button. */
  readonly invitation = input.required<string>();
  readonly state = input.required<'loading' | 'error' | 'ready'>();
  /** The customer is signed in: read what the page shows (again after an error). */
  readonly retry = output();

  private readonly checked = signal(false);
  protected readonly shown = computed(() => {
    const session = this.session.state().kind;
    return !this.checked() || session === 'loading'
      ? 'loading'
      : session === 'unavailable'
        ? 'error'
        : session === 'signed-out'
          ? 'signed-out'
          : this.state();
  });

  constructor() {
    const meta = inject(Meta);
    meta.updateTag({ name: 'robots', content: 'noindex' });
    inject(DestroyRef).onDestroy(() => meta.removeTag('name="robots"'));
    afterNextRender(async () => {
      await this.session.load();
      this.checked.set(true);
      if (this.session.signedIn()) {
        this.retry.emit();
      }
    });
  }

  protected signIn(): void {
    this.session.openSignIn(this.router.url);
  }
}
