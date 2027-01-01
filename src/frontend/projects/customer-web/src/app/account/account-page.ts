import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  computed,
  effect,
  inject,
  signal,
  viewChild,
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
import { EmptyScene } from '../ui/empty-scene';
import { Reveal } from '../ui/reveal';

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
  imports: [EmptyScene, Reveal, ProfileForm, MarketingPreference, SavedTravellers],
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
          <div class="card empty-state arrive">
            <app-empty-scene />
            <p class="quote">Travel lighter: we remember the details.</p>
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
        <div class="card who arrive">
          <span class="avatar" aria-hidden="true">
            @if (initial()) {
              {{ initial() }}
            } @else {
              <svg class="icon" viewBox="0 0 24 24">
                <path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2" />
                <circle cx="12" cy="7" r="4" />
              </svg>
            }
          </span>
          <p class="who-text">
            <strong>{{ account.profile.displayName || 'Welcome aboard' }}</strong>
            <span>{{ account.profile.contactEmail || 'Add your details to book faster' }}</span>
          </p>
        </div>
        <div class="columns">
          <nav class="card menu arrive" aria-label="Your account" [style.--at]="section()">
            <span class="indicator" aria-hidden="true"></span>
            @for (name of sections; track name; let i = $index) {
              <button
                type="button"
                [attr.aria-current]="section() === i ? 'true' : null"
                (click)="goTo(i)"
              >
                {{ name }}
              </button>
            }
          </nav>
          <div #list class="sections">
            <app-profile-form
              appReveal
              class="arrive"
              [profile]="account.profile"
              (saved)="profileSaved($event)"
            />
            <app-marketing-preference
              appReveal
              class="arrive"
              [style.--i]="1"
              [consent]="account.consent"
              [hasContactEmail]="!!account.profile.contactEmail"
              (saved)="consentSaved($event)"
            />
            <app-saved-travellers
              appReveal
              class="arrive"
              [style.--i]="2"
              [initial]="account.travellers"
            />
          </div>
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
    }
    .sections > * {
      display: block;
    }
    /* Who this is: an initial in a soft ring, the name and the contact email. */
    .who {
      display: flex;
      align-items: center;
      gap: var(--space-4);
      padding: var(--space-5);
    }
    .avatar {
      display: grid;
      flex: none;
      place-items: center;
      width: 4rem;
      height: 4rem;
      margin: 5px;
      border-radius: 50%;
      background: var(--color-brand-soft);
      color: var(--color-accent-text);
      font-size: var(--text-2xl);
      font-weight: 700;
      box-shadow:
        0 0 0 3px var(--color-surface),
        0 0 0 5px var(--color-brand);
    }
    .who-text {
      display: grid;
      min-width: 0;
      overflow-wrap: anywhere;
      color: var(--color-muted);
    }
    .who-text strong {
      font-size: var(--text-xl);
      color: var(--color-ink);
    }
    /* The page's sections, with one soft orange pill that slides to the one in view. */
    .menu {
      position: relative;
      isolation: isolate;
      display: grid;
      grid-template-columns: repeat(3, minmax(0, 1fr));
      padding: var(--space-2);
    }
    .menu button {
      min-height: 48px;
      padding: var(--space-1) var(--space-2);
      border: 0;
      border-radius: var(--radius-md);
      background: none;
      color: var(--color-ink-2);
      font-size: var(--text-sm);
      font-weight: 600;
      line-height: 1.2;
      cursor: pointer;
      transition: color var(--duration-quick) var(--ease-out);
    }
    .menu button:hover {
      color: var(--color-ink);
    }
    .menu button[aria-current] {
      color: var(--color-accent-text);
      font-weight: 700;
    }
    .indicator {
      position: absolute;
      inset-block: var(--space-2);
      inset-inline-start: var(--space-2);
      z-index: -1;
      width: calc((100% - 2 * var(--space-2)) / 3);
      border-radius: var(--radius-md);
      background: var(--color-brand-soft);
      transform: translateX(calc(var(--at) * 100%));
      transition: transform var(--duration-fill) var(--ease-smooth);
    }
    :host-context([dir='rtl']) .indicator {
      transform: translateX(calc(var(--at) * -100%));
    }
    .columns {
      display: grid;
      gap: var(--space-5);
    }
    @media (min-width: 900px) {
      .columns {
        grid-template-columns: 15rem minmax(0, 1fr);
        align-items: start;
      }
      .menu {
        position: sticky;
        inset-block-start: calc(var(--header-height) + var(--space-4));
        grid-template-columns: minmax(0, 1fr);
      }
      .menu button {
        padding-inline: var(--space-4);
        text-align: start;
      }
      .indicator,
      :host-context([dir='rtl']) .indicator {
        inset: var(--space-2) var(--space-2) auto;
        width: auto;
        height: 48px;
        transform: translateY(calc(var(--at) * 100%));
      }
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

  /** The menu: the page's sections in order, and the one in view. */
  protected readonly sections = ['Your details', 'Email preferences', 'Saved travellers'] as const;
  protected readonly section = signal(0);
  private readonly list = viewChild<ElementRef<HTMLElement>>('list');
  private menuHoldsUntil = 0;

  protected readonly initial = computed(() => {
    const profile = this.account()?.profile;
    return (profile?.displayName || profile?.contactEmail || '').trim().charAt(0).toUpperCase();
  });

  // Scrolling moves the menu's indicator to the section under the header.
  private readonly follow = effect((onCleanup) => {
    const list = this.list()?.nativeElement;
    if (!list || typeof IntersectionObserver !== 'function') {
      return;
    }
    const observer = new IntersectionObserver(
      (entries) => {
        const at = entries.find((entry) => entry.isIntersecting)?.target;
        if (at && performance.now() > this.menuHoldsUntil) {
          this.section.set([...list.children].indexOf(at));
        }
      },
      { rootMargin: '-25% 0px -70% 0px' },
    );
    [...list.children].forEach((child) => observer.observe(child));
    onCleanup(() => observer.disconnect());
  });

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

  /** Shows a section and moves the keyboard to it. */
  protected goTo(index: number): void {
    const section = this.list()?.nativeElement.children[index];
    this.section.set(index);
    this.menuHoldsUntil = performance.now() + 900; // not the sections it passes on the way
    const reduced =
      typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches;
    section?.scrollIntoView?.({ behavior: reduced ? 'auto' : 'smooth', block: 'start' });
    const heading = section?.querySelector<HTMLElement>('h2');
    heading?.setAttribute('tabindex', '-1');
    heading?.focus({ preventScroll: true });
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
