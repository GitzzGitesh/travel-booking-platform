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
 * The sign-in page (ADR 0052, CUS-11). It asks for no email or password: the tenant's own page does (ADR 0008), so a
 * field here would go nowhere. It offers "Sign in" or "Create account" at the customer tenant, with a clear message
 * when a sign-in was cancelled or failed, or when sign-in is not available. It returns only to a local path, never
 * to itself (`safeReturnUrl`), and a signed-in customer goes straight there. Client-rendered and kept out of search
 * engines.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  selector: 'app-sign-in-page',
  template: `
    <!-- Behind everything, the header and the footer too; it stays put while the page scrolls. -->
    <div class="photo" aria-hidden="true"><div class="zoom"></div></div>
    <div class="scene">
      <div class="page">
        <div class="glass-card">
          <!-- Decorative: the page's name follows, and the header's logo is the link home. -->
          <img class="logo" src="/brand/ahlan-trips-logo.png" alt="" width="957" height="313" />
          <h1>{{ mode() === 'sign-up' ? 'Create your account' : 'Welcome back' }}</h1>

          @switch (message()) {
            @case ('cancelled') {
              <div class="told" role="alert">
                <p>Sign-in was cancelled. You can try again whenever you are ready.</p>
              </div>
            }
            @case ('failed') {
              <div class="told wrong" role="alert">
                <p>We could not sign you in. Please try again.</p>
              </div>
            }
            @case ('unavailable') {
              <div class="told" role="alert">
                <p>
                  Sign-in is not available right now. Please try again a little later; you can still
                  search for flights and hotels.
                </p>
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
          </form>
        </div>
      </div>
    </div>
  `,
  styles: `
    /* The photograph fills the window, fixed; a dark veil at its top keeps the header's words readable. */
    .photo {
      position: fixed;
      inset: 0;
      z-index: -1;
      overflow: hidden;
      background: #8a6a6d;
    }
    .zoom {
      position: absolute;
      inset: 0;
      background: url('/images/hero/hotels-2000.webp') 50% 40% / cover;
      animation: drift 32s ease-in-out infinite alternate;
    }
    @media (max-width: 899.98px) {
      .zoom {
        background-image: url('/images/hero/hotels-1280.webp');
      }
    }
    /* On a wide window the plane flies beside the card, not behind it. */
    @media (min-width: 900px) and (min-aspect-ratio: 11/10) {
      .zoom {
        background-position: 100% 60%;
        background-size: 150%;
      }
    }
    .photo::after {
      content: '';
      position: absolute;
      inset: 0;
      background: linear-gradient(
        rgb(30 12 18 / 0.66),
        rgb(30 12 18 / 0.5) 5rem,
        transparent 14rem
      );
    }
    @keyframes drift {
      to {
        transform: scale(1.14) translate(-1.5%, 1%);
      }
    }
    /* Under the header, which is see-through here (app-pro.css). */
    .scene {
      display: grid;
      align-items: center;
      min-height: 100dvh;
      margin-block-start: calc(-1 * var(--header-height));
      padding-block: calc(var(--header-height) + var(--space-5)) var(--space-7);
    }
    @keyframes card-in {
      from {
        opacity: 0;
        transform: translateY(16px) scale(0.95);
      }
    }
    .told {
      padding: var(--space-3) var(--space-4);
      border-radius: 12px;
      background: rgb(255 255 255 / 0.72);
      box-shadow: inset 0 0 0 1px var(--color-brand);
      color: var(--color-ink);
      font-size: var(--text-sm);
      font-weight: 600;
      text-align: start;
      animation: told-in var(--duration-base) var(--ease-smooth);
    }
    .told.wrong {
      box-shadow: inset 0 0 0 1.5px var(--color-danger);
      animation: told-shake var(--duration-shake) var(--ease-in-out);
    }
    @keyframes told-shake {
      20%,
      60% {
        transform: translateX(-6px);
      }
      40%,
      80% {
        transform: translateX(6px);
      }
    }
    @keyframes told-in {
      from {
        opacity: 0;
        transform: translateY(-6px);
      }
    }
    .glass-card {
      display: grid;
      gap: var(--space-4);
      max-width: 27rem;
      margin-inline: auto;
      padding: var(--space-6);
      border: 1px solid rgb(255 255 255 / 0.6);
      border-radius: 24px;
      /* Frosted glass. Its words are all ink: 5:1 even over the darkest part of the photograph. */
      background: rgb(255 255 255 / 0.55);
      -webkit-backdrop-filter: blur(18px) saturate(160%);
      backdrop-filter: blur(18px) saturate(160%);
      animation: card-in 480ms var(--ease-smooth) backwards;
      box-shadow: 0 24px 60px rgb(40 16 20 / 0.28);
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
      .logo,
      .glass-card,
      .told,
      .told.wrong,
      .zoom {
        animation: none;
      }
    }
    /* No blur to read through: nearly solid instead. */
    @supports not ((backdrop-filter: blur(1px)) or (-webkit-backdrop-filter: blur(1px))) {
      .glass-card {
        background: rgb(255 255 255 / 0.92);
      }
    }
    @media (prefers-reduced-transparency: reduce) {
      .glass-card {
        background: var(--color-surface);
        -webkit-backdrop-filter: none;
        backdrop-filter: none;
      }
    }
    h1 {
      font-size: var(--text-large-title);
      font-weight: 700;
    }
    .note {
      font-size: var(--text-sm);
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
    this.pressed() && this.unavailable() ? 'unavailable' : this.error,
  );

  // A development build may still use the Api's Development stand-in without a tenant (customer-session.ts).
  private readonly unavailable = computed(
    () => this.available() === false && !this.developmentBuild,
  );
  /** Without a tenant the button only says so, once pressed: nobody is met by an error before doing anything. */
  private readonly pressed = signal(false);
  protected readonly disabled = computed(() => this.signingIn() || this.available() === null);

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
    if (this.unavailable()) {
      this.pressed.set(true);
      return;
    }
    this.signingIn.set(true);
    void this.session.signIn(this.returnUrl, mode);
  }
}
