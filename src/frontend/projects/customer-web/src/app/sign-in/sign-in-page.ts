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
    <div class="page support-page sign-in-page">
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

      <div class="card section choices">
        @if (available() === null) {
          <p role="status" class="note">Checking sign-in…</p>
        }
        <div class="buttons">
          <button
            type="button"
            class="btn btn-primary"
            [disabled]="disabled()"
            (click)="signIn('sign-in')"
          >
            Sign in
          </button>
          <button
            type="button"
            class="btn btn-outline"
            [disabled]="disabled()"
            (click)="signIn('sign-up')"
          >
            Create account
          </button>
        </div>
        <p class="note">
          You continue on our secure sign-in page, then come back here. We never see your password.
        </p>
      </div>
    </div>
  `,
  styleUrl: '../ui/support-page.css',
  styles: `
    .choices {
      max-width: var(--form-column-max);
    }
    .buttons {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-3);
    }
    .note {
      color: var(--color-muted);
    }
    .alert {
      max-width: var(--form-column-max);
    }
  `,
})
export class SignInPage {
  private readonly session = inject(CustomerSession);
  private readonly router = inject(Router);
  private readonly developmentBuild = inject(DEVELOPMENT_BUILD);
  private readonly query = inject(ActivatedRoute).snapshot.queryParamMap;

  /** Where to go after signing in: a local path, never this page (no loop), otherwise `/`. */
  protected readonly returnUrl = safeReturnUrl(this.query.get('returnUrl'));

  /** Whether the customer tenant is configured; null until the server answers (a failed answer counts as no). */
  protected readonly available = signal<boolean | null>(null);
  private readonly signingIn = signal(false);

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
