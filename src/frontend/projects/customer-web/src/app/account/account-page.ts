import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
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
import { AccountNav } from './account-shell';
import { DeleteAccount, PaymentMethods, SignedInDevices } from './account-security';
import { EmptyScene } from '../ui/empty-scene';
import { Icon, type IconName } from '../ui/icon';
import { PageBand } from '../ui/page-band';
import { Reveal } from '../ui/reveal';

interface Account {
  profile: ProfileResponse;
  consent: MarketingConsentResponse;
  travellers: SavedTravellersResponse;
}

/**
 * "My account" (ADR 0051): the signed-in customer's contact details, marketing preference and saved travellers, all
 * for "me" (the server knows who from the session). Client-rendered (ADR 0009) and kept out of search engines.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    AccountNav,
    DeleteAccount,
    EmptyScene,
    Icon,
    PageBand,
    PaymentMethods,
    Reveal,
    ProfileForm,
    MarketingPreference,
    SavedTravellers,
    SignedInDevices,
  ],
  selector: 'app-account-page',
  template: `
    <app-page-band heading="My account" photo="/images/hero/hotels-1280.webp">
      @if (account(); as account) {
        <div class="who arrive">
          <span class="avatar">
            <span aria-hidden="true">
              @if (initial()) {
                {{ initial() }}
              } @else {
                <svg class="icon" viewBox="0 0 24 24">
                  <path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2" />
                  <circle cx="12" cy="7" r="4" />
                </svg>
              }
            </span>
            <button type="button" class="edit" aria-label="Edit your details" (click)="goTo(0)">
              <svg class="icon" viewBox="0 0 24 24" aria-hidden="true">
                <path d="M12 20h9M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4z" />
              </svg>
            </button>
          </span>
          <div class="who-text">
            <strong>{{ account.profile.displayName || 'Welcome aboard' }}</strong>
            <ul>
              @if (account.profile.contactEmail; as email) {
                <li><app-icon name="mail" />{{ email }}</li>
              }
              @if (account.profile.contactPhone; as phone) {
                <li><app-icon name="phone" />{{ phone }}</li>
              }
              @if (!account.profile.contactEmail && !account.profile.contactPhone) {
                <li>Add your details to book faster</li>
              }
            </ul>
          </div>
        </div>
      }
    </app-page-band>
    <div class="page account">
      <app-account-nav />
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
        <div class="columns">
          <nav class="card menu arrive" aria-label="On this page" [style.--at]="section()">
            <span class="indicator" aria-hidden="true"></span>
            @for (name of sections; track name; let i = $index) {
              <button
                type="button"
                [attr.aria-current]="section() === i ? 'true' : null"
                (click)="goTo(i)"
              >
                <app-icon [name]="sectionIcons[i]" />
                <span>{{ name }}</span>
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
            <app-payment-methods appReveal class="arrive" [style.--i]="3" />
            <app-signed-in-devices appReveal class="arrive" [style.--i]="4" />
            <app-delete-account appReveal class="arrive" [style.--i]="5" />
          </div>
        </div>
      }
    </div>
  `,
  styles: `
    .account {
      display: grid;
      gap: var(--space-5);
      padding-block: var(--space-5) var(--space-8);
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
      padding-block: var(--space-2);
    }
    .avatar {
      position: relative;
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
    /* The badge on the ring: to the details below. */
    .edit {
      position: absolute;
      inset-block-end: -6px;
      inset-inline-end: -8px;
      display: grid;
      place-items: center;
      width: 30px;
      height: 30px;
      padding: 0;
      border: 2px solid var(--color-surface);
      border-radius: 50%;
      background: var(--color-brand);
      color: var(--color-on-brand);
      font-size: 0.6875rem;
      cursor: pointer;
      transition: scale var(--duration-quick) var(--ease-out);
    }
    .edit:hover {
      scale: 1.1;
    }
    .who-text {
      display: grid;
      min-width: 0;
      gap: var(--space-1);
      overflow-wrap: anywhere;
    }
    .who-text strong {
      font-size: var(--text-title);
    }
    .who-text ul {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-1) var(--space-5);
      margin: 0;
      padding: 0;
      list-style: none;
    }
    .who-text li {
      display: inline-flex;
      align-items: center;
      gap: var(--space-2);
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
      display: grid;
      justify-items: center;
      align-content: center;
      gap: 2px;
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
      color: var(--color-accent-text);
    }
    .menu button[aria-current] {
      background: var(--color-brand-soft);
      color: var(--color-accent-text);
      font-weight: 700;
    }
    .indicator {
      position: absolute;
      inset-block: var(--space-2);
      inset-inline-start: var(--space-2);
      z-index: -1;
      display: none; /* the sections take two rows here: the current one has its own background */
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
      .menu button,
      .menu button[aria-current] {
        background: none;
      }
      .menu button {
        grid-template-columns: auto minmax(0, 1fr);
        justify-items: start;
        align-items: center;
        gap: var(--space-3);
        padding-inline: var(--space-4);
        text-align: start;
      }
      .indicator,
      :host-context([dir='rtl']) .indicator {
        display: block;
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
  private readonly injector = inject(Injector);

  protected readonly state = signal<'loading' | 'signed-out' | 'error' | 'loaded'>('loading');
  protected readonly account = signal<Account | null>(null);

  /** The menu: the page's sections in order, and the one in view. */
  protected readonly sections = [
    'Your details',
    'Email preferences',
    'Saved travellers',
    'Payment methods',
    'Signed-in devices',
    'Delete account',
  ] as const;
  protected readonly sectionIcons: readonly IconName[] = [
    'user',
    'mail',
    'users',
    'wallet',
    'shield',
    'cancel',
  ];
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
      if (this.router.parseUrl(this.router.url).fragment === 'email') {
        afterNextRender(() => this.goTo(1), { injector: this.injector });
      }
    } catch (error) {
      this.state.set(
        error instanceof HttpErrorResponse && error.status === 401 ? 'signed-out' : 'error',
      );
    }
  }
}
