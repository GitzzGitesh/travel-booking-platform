import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  afterNextRender,
  effect,
  inject,
  signal,
} from '@angular/core';
import { Meta } from '@angular/platform-browser';
import { Router } from '@angular/router';
import {
  Api,
  getCustomerProfile,
  getMarketingConsent,
  listSavedTravellers,
  type MarketingConsentResponse,
  type ProfileResponse,
  type SavedTravellersResponse,
} from '@travel-booking/api-client';
import { CustomerSession } from '../customer-session';
import { MarketingPreference } from './marketing-preference';
import { ProfileForm } from './profile-form';
import { SavedTravellers } from './saved-travellers';

interface Account {
  profile: ProfileResponse;
  consent: MarketingConsentResponse;
  travellers: SavedTravellersResponse;
}

/**
 * "Your account" (ADR 0051): the signed-in customer's contact details, marketing preference and saved travellers, all
 * for "me" (the server knows who from the session). Client-rendered (ADR 0009) and kept out of search engines.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ProfileForm, MarketingPreference, SavedTravellers],
  selector: 'app-account-page',
  template: `
    <div class="page account">
      <h1>Your account</h1>
      @switch (state()) {
        @case ('loading') {
          <p role="status">Loading your account…</p>
          <div class="sections" aria-hidden="true">
            @for (i of [1, 2, 3]; track i) {
              <div class="card sk-section">
                <span class="skeleton"></span>
                <span class="skeleton"></span>
                <span class="skeleton"></span>
              </div>
            }
          </div>
        }
        @case ('signed-out') {
          <div class="card state">
            <p class="note">Sign in to manage your details and saved travellers.</p>
            <button type="button" class="btn btn-primary" (click)="signIn()">Sign in</button>
          </div>
        }
        @case ('error') {
          <div class="alert alert-error state-error" role="alert">
            <p>We could not load your account. Please try again.</p>
            <button type="button" class="btn btn-outline btn-sm" (click)="retry()">
              Try again
            </button>
          </div>
        }
      }
      @if (account(); as account) {
        <div class="sections">
          <app-profile-form [profile]="account.profile" (saved)="profileSaved($event)" />
          <app-marketing-preference
            [consent]="account.consent"
            [hasContactEmail]="!!account.profile.contactEmail"
            (saved)="consentSaved($event)"
          />
          <app-saved-travellers [initial]="account.travellers" />
        </div>
      }
    </div>
  `,
  styles: `
    .account {
      display: grid;
      gap: var(--space-5);
      padding-block: var(--space-6) var(--space-8);
    }
    h1 {
      font-size: var(--text-large-title);
      font-weight: 700;
      letter-spacing: -0.025em;
    }
    .sections {
      display: grid;
      gap: var(--space-5);
      max-width: var(--form-column-max);
    }
    .state {
      display: grid;
      justify-items: center;
      gap: var(--space-4);
      padding: var(--space-7) var(--space-5);
      color: var(--color-muted);
      text-align: center;
    }
    .state-error {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-3);
    }
    .sk-section {
      display: grid;
      gap: var(--space-3);
      padding: var(--space-5);
    }
    .sk-section .skeleton {
      height: 14px;
    }
    .sk-section .skeleton:first-child {
      width: 35%;
      height: 22px;
    }
    .sk-section .skeleton:last-child {
      width: 70%;
    }
  `,
})
export class AccountPage {
  private readonly api = inject(Api);
  private readonly session = inject(CustomerSession);
  private readonly router = inject(Router);

  protected readonly state = signal<'loading' | 'signed-out' | 'error' | 'loaded'>('loading');
  protected readonly account = signal<Account | null>(null);

  // Once the session ends (expired, signed out elsewhere), the customer's details leave the screen.
  private readonly clearOnSignOut = effect(() => {
    if (this.session.state().kind === 'signed-out' && this.state() === 'loaded') {
      this.account.set(null);
      this.state.set('signed-out');
    }
  });

  constructor() {
    const meta = inject(Meta);
    meta.updateTag({ name: 'robots', content: 'noindex' });
    inject(DestroyRef).onDestroy(() => meta.removeTag('name="robots"'));
    afterNextRender(() => void this.load()); // client-rendered only (ADR 0009)
  }

  protected signIn(): void {
    this.session.openSignIn(this.router.url);
  }

  protected retry(): void {
    this.state.set('loading');
    void this.load();
  }

  protected profileSaved(profile: ProfileResponse): void {
    this.account.update((account) => (account ? { ...account, profile } : account));
  }

  protected consentSaved(consent: MarketingConsentResponse): void {
    this.account.update((account) => (account ? { ...account, consent } : account));
  }

  private async load(): Promise<void> {
    await this.session.load();
    if (!this.session.signedIn()) {
      this.state.set(this.session.state().kind === 'unavailable' ? 'error' : 'signed-out');
      return;
    }
    try {
      const [profile, consent, travellers] = await Promise.all([
        this.api.invoke(getCustomerProfile),
        this.api.invoke(getMarketingConsent),
        this.api.invoke(listSavedTravellers),
      ]);
      this.account.set({ profile, consent, travellers });
      this.state.set('loaded');
    } catch (error) {
      this.state.set(
        error instanceof HttpErrorResponse && error.status === 401 ? 'signed-out' : 'error',
      );
    }
  }
}
