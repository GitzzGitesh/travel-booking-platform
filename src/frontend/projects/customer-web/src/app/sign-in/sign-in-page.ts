import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { Meta } from '@angular/platform-browser';
import { ActivatedRoute, Router } from '@angular/router';
import {
  CustomerSession,
  DEVELOPMENT_BUILD,
  safeReturnUrl,
  type SignInMode,
} from '../customer-session';

/** The `error` values the server (ADR 0052) and this page use; any other value is ignored, never shown. */
type SignInError = 'cancelled' | 'failed' | 'unavailable';

const errors: ReadonlySet<string> = new Set<SignInError>(['cancelled', 'failed', 'unavailable']);

/**
 * The sign-in page (ADR 0052, CUS-11): "Sign in" or "Create account" at the customer tenant, with a clear message
 * when a sign-in was cancelled or failed, or when sign-in is not available. It returns only to a local path, never
 * to itself (`safeReturnUrl`), and a signed-in customer goes straight there. Client-rendered and kept out of search
 * engines.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  selector: 'app-sign-in-page',
  template: `
    <div class="scene">
      <div class="page">
        <div class="glass-card arrive">
          <!-- Decorative: the page's name follows, and the header's logo is the link home. -->
          <img class="logo" src="/brand/ahlan-trips-logo.png" alt="" width="957" height="313" />
          <h1>Sign in</h1>
          <p class="lead">Sign in to book, see your trips and manage your account.</p>

          @switch (message()) {
            @case ('cancelled') {
              <div class="alert alert-info" role="alert">
                <p>Sign-in was cancelled. You can try again whenever you are ready.</p>
              </div>
            }
            @case ('failed') {
              <div class="alert alert-error" role="alert">
                <p>We could not sign you in. Please try again.</p>
              </div>
            }
            @case ('unavailable') {
              <div class="alert alert-warning" role="alert">
                <p>Sign-in is not available right now. Please try again later.</p>
              </div>
            }
          }

          <form class="choices" (submit)="$event.preventDefault(); signIn(mode())">
            <fieldset class="modes">
              <legend class="visually-hidden">What would you like to do?</legend>
              <div class="segmented" [attr.data-mode]="mode()">
                @for (option of modes; track option.mode) {
                  <label>
                    <input
                      type="radio"
                      name="mode"
                      [value]="option.mode"
                      [checked]="mode() === option.mode"
                      [disabled]="signingIn()"
                      (change)="mode.set(option.mode)"
                    />
                    {{ option.label }}
                  </label>
                }
              </div>
            </fieldset>
            @if (available() === null) {
              <p role="status" class="note">Checking sign-in…</p>
            }
            <button
              type="submit"
              class="btn btn-primary btn-lg"
              [attr.data-morph]="session.signedIn() ? 'done' : signingIn() ? 'busy' : null"
              [disabled]="disabled()"
            >
              {{ mode() === 'sign-up' ? 'Create account' : 'Sign in' }}
            </button>
            <p class="note">
              You continue on our secure sign-in page, then come back here. We never see your
              password.
            </p>
          </form>
        </div>
      </div>
    </div>
  `,
  styles: `
    /* A destination, blurred in the file itself, behind one frosted card. */
    .scene {
      display: grid;
      align-items: center;
      min-height: calc(100dvh - var(--header-height));
      padding-block: var(--space-7);
      background: #8a6a6d url('/images/hero/sign-in-blur.webp') center / cover;
    }
    .glass-card {
      display: grid;
      gap: var(--space-4);
      max-width: 27rem;
      margin-inline: auto;
      padding: var(--space-6);
      border-radius: var(--radius-card);
      background: var(--glass-bg-strong);
      -webkit-backdrop-filter: var(--glass-filter);
      backdrop-filter: var(--glass-filter);
      box-shadow:
        inset 0 0 0 1px var(--glass-highlight),
        var(--shadow-float);
      text-align: center;
    }
    /* The logo draws in from its suitcase to the end of its name. */
    .logo {
      width: auto;
      height: 52px;
      margin-inline: auto;
      animation: logo-in 800ms var(--ease-smooth) 120ms backwards;
    }
    @keyframes logo-in {
      from {
        opacity: 0;
        transform: translateX(-12px);
        clip-path: inset(0 100% 0 0);
      }
      to {
        clip-path: inset(0);
      }
    }
    @media (prefers-reduced-motion: reduce) {
      .logo {
        animation: none;
      }
    }
    h1 {
      font-size: var(--text-title);
      font-weight: 700;
    }
    .lead,
    .note {
      color: var(--color-label);
    }
    .note {
      font-size: var(--text-sm);
    }
    .alert {
      text-align: start;
    }
    .choices {
      display: grid;
      gap: var(--space-4);
    }
    .modes {
      margin: 0;
      padding: 0;
      border: 0;
    }
    /* Two equal halves; the white pill slides to the chosen one. */
    .segmented {
      position: relative;
      isolation: isolate;
      display: grid;
      grid-template-columns: 1fr 1fr;
      width: 100%;
    }
    .segmented::before {
      content: '';
      position: absolute;
      inset-block: 3px;
      inset-inline-start: 3px;
      z-index: -1;
      width: calc(50% - 4px);
      border-radius: var(--radius-pill);
      background: var(--color-surface);
      box-shadow: var(--shadow-thumb);
      transition: transform var(--duration-toggle) var(--ease-smooth);
    }
    .segmented[data-mode='sign-up']::before {
      transform: translateX(calc(100% + 2px));
    }
    :host-context([dir='rtl']) .segmented[data-mode='sign-up']::before {
      transform: translateX(calc(-100% - 2px));
    }
    .segmented label:has(input:checked) {
      background: transparent;
      box-shadow: none;
    }
  `,
})
export class SignInPage {
  protected readonly session = inject(CustomerSession);
  private readonly router = inject(Router);
  private readonly developmentBuild = inject(DEVELOPMENT_BUILD);
  private readonly query = inject(ActivatedRoute).snapshot.queryParamMap;

  /** Where to go after signing in: a local path, never this page (no loop), otherwise `/`. */
  protected readonly returnUrl = safeReturnUrl(this.query.get('returnUrl'));

  /** Whether the customer tenant is configured; null until the server answers (a failed answer counts as no). */
  protected readonly available = signal<boolean | null>(null);
  protected readonly signingIn = signal(false);

  /** Which of the two the customer wants; one button then does it. */
  protected readonly mode = signal<SignInMode>('sign-in');
  protected readonly modes: readonly { mode: SignInMode; label: string }[] = [
    { mode: 'sign-in', label: 'Sign in' },
    { mode: 'sign-up', label: 'Create account' },
  ];

  private readonly error = ((value) =>
    value && errors.has(value) ? (value as SignInError) : null)(this.query.get('error'));

  protected readonly message = computed<SignInError | null>(() =>
    this.available() === false ? 'unavailable' : this.error,
  );

  // A development build may still use the Api's Development stand-in without a tenant (customer-session.ts).
  protected readonly disabled = computed(
    () =>
      this.signingIn() ||
      this.available() === null ||
      (this.available() === false && !this.developmentBuild),
  );

  constructor() {
    const meta = inject(Meta);
    meta.updateTag({ name: 'robots', content: 'noindex' });
    inject(DestroyRef).onDestroy(() => meta.removeTag('name="robots"'));

    void this.session.load();
    effect(() => {
      if (this.session.signedIn()) {
        void this.router.navigateByUrl(this.returnUrl, { replaceUrl: true });
      }
    });

    this.session.options().then(
      (options) => this.available.set(options.available),
      () => this.available.set(false),
    );
  }

  protected signIn(mode: SignInMode): void {
    this.signingIn.set(true);
    void this.session.signIn(this.returnUrl, mode);
  }
}
