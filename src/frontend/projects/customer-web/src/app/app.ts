import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { DOCUMENT, Location } from '@angular/common';
import { toSignal } from '@angular/core/rxjs-interop';
import {
  IsActiveMatchOptions,
  NavigationEnd,
  NavigationStart,
  Router,
  RouterLink,
  RouterLinkActive,
  RouterOutlet,
} from '@angular/router';
import { filter, first, map } from 'rxjs';
import { CustomerSession, safeReturnUrl, signInPage } from './customer-session';
import { SiteFooter } from './site-footer/site-footer';
import { closeOnBackdropClick, openSheet } from './ui/dialog';
import { CinematicIntro } from './ui/cinematic-intro';
import { rippleOnPress } from './ui/ripple';
import { NoticeBell } from './account/notice-bell';
import { Icon } from './ui/icon';
import { smoothScroll } from './ui/smooth-scroll';

/** The pages that open on the search hero, whose photograph runs under the header. */
const heroPaths = new Set(['/', '/hotels']);

/** Home, the searches and the route pages ("/flights/tunis-paris"), which keep their own look (production.css). */
function isSearchPage(path: string): boolean {
  return heroPaths.has(path) || path.startsWith('/flights/');
}

/** How far down the page "Back to top" appears. */
const farAfter = 700;

/** How far the page scrolls before the header turns solid and shows the products. */
const scrolledAfter = 24;

@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    '(document:click)': 'documentClick($event)',
    '[class.pro]': 'pro()',
    '[class.immersive]': 'immersive()',
  },
  imports: [
    CinematicIntro,
    Icon,
    NoticeBell,
    RouterLink,
    RouterLinkActive,
    RouterOutlet,
    SiteFooter,
  ],
  selector: 'app-root',
  styleUrls: ['./app.css', './app-pro.css'],
  templateUrl: './app.html',
})
export class App {
  /** Products shown as coming soon: navigation placeholders only, with no routes behind them (none today). */
  protected readonly comingSoon: readonly string[] = [];
  /** Flights is the home page: it stays current on a results URL ("/?from=TUN&to=CDG"), whatever the query. */
  protected readonly flightsActive: IsActiveMatchOptions = {
    paths: 'exact',
    queryParams: 'ignored',
    fragment: 'ignored',
    matrixParams: 'ignored',
  };
  protected readonly menuOpen = signal(false);
  protected readonly session = inject(CustomerSession);
  protected readonly signingOut = signal(false);
  private readonly router = inject(Router);
  protected readonly closeOnBackdropClick = closeOnBackdropClick;

  /** The signed-in "Account" disclosure (ADR 0052): My trips, Account and Sign out. */
  protected readonly accountOpen = signal(false);
  private readonly accountButton = viewChild<ElementRef<HTMLButtonElement>>('accountButton');
  private readonly accountMenu = viewChild<ElementRef<HTMLElement>>('accountMenu');

  private readonly menu = viewChild.required<ElementRef<HTMLDialogElement>>('menu');
  private readonly menuButton = viewChild.required<ElementRef<HTMLButtonElement>>('menuButton');
  private readonly brand = viewChild.required<ElementRef<HTMLAnchorElement>>('brand');

  private readonly url = toSignal(
    this.router.events.pipe(
      filter((event) => event instanceof NavigationEnd),
      map((event) => event.urlAfterRedirects),
    ),
    // The real address from the start: before the first navigation ends the router still says '/', which would turn
    // the header see-through on any page while the app hydrates.
    { initialValue: inject(Location).path() || '/' },
  );

  private readonly path = computed(() => this.url().split(/[?#]/)[0] || '/');

  /** "Sign in" opens the sign-in page, which returns here afterwards (never to itself: no loop). */
  protected readonly signInPage = signInPage;
  protected readonly signInParams = computed(() => {
    const returnUrl = safeReturnUrl(this.url());
    return returnUrl === '/' ? {} : { returnUrl };
  });

  /**
   * The site notice (ADR 0052): after a sign-out (here, or back from the tenant at `/?signed-out=1`), or when the session ended mid-page
   * (F-130: the page stays, and signing in again returns to it).
   */
  private readonly noticeDismissed = signal(false);
  /** Signed out from this page just now, so the notice shows before (or without) the tenant's own sign-out. */
  private readonly justSignedOut = signal(false);
  protected readonly notice = computed<'expired' | 'signed-out' | null>(() => {
    if (this.noticeDismissed()) {
      return null;
    }
    const state = this.session.state();
    if (state.kind === 'signed-out' && state.reason === 'expired') {
      return 'expired';
    }
    return (this.justSignedOut() || /[?&]signed-out=1(?:&|#|$)/.test(this.url())) &&
      state.kind !== 'signed-in'
      ? 'signed-out'
      : null;
  });

  /**
   * The home page's intro (ADR 0055) is in its HTML, unseen, so it can cover the page from the first paint; the element
   * goes as soon as it has ended or is known not to play (ui/cinematic-intro.ts).
   */
  protected readonly introPossible = signal((inject(Location).path() || '/') === '/');

  /** Set in the browser only: the server-side render is always at the top of the page. */
  protected readonly scrolled = signal(false);

  /** At the top of a search page the header is see-through over the hero photograph. */
  protected readonly overHero = computed(() => heroPaths.has(this.path()) && !this.scrolled());

  /** The pages with the production design system (production.css). */
  protected readonly pro = computed(() => !isSearchPage(this.path()));
  /** The sign-in page: its photograph runs behind the header and the footer. */
  protected readonly immersive = computed(() => this.path() === signInPage);
  protected readonly far = signal(false);

  constructor() {
    void this.session.load(); // in the browser only: the server-side render is always signed out (ADR 0028)

    // Over the hero the header's product links go (the hero's switch has them), whether the page scrolled back up or
    // a link opened a search page: focus on one moves to the logo before the link is removed, so it is never lost.
    const document = inject(DOCUMENT);
    effect(() => {
      if (this.overHero() && document.activeElement?.closest('.site-header .product')) {
        this.brand().nativeElement.focus({ preventScroll: true });
      }
    });

    const destroyRef = inject(DestroyRef);
    afterNextRender(() => {
      const onScroll = (): void => {
        this.scrolled.set(window.scrollY > scrolledAfter);
        this.far.set(window.scrollY > farAfter);
      };
      window.addEventListener('scroll', onScroll, { passive: true });
      onScroll();

      destroyRef.onDestroy(() => window.removeEventListener('scroll', onScroll));

      // Presentation only: the search hero's load motion plays on the document's first page alone (styles.css).
      const navigated = this.router.events
        .pipe(first((event) => event instanceof NavigationStart && event.id > 1))
        .subscribe(() => document.documentElement.setAttribute('data-navigated', ''));
      destroyRef.onDestroy(() => navigated.unsubscribe());

      smoothScroll(destroyRef);
      rippleOnPress(destroyRef);
    });
  }

  protected toTop(): void {
    const reduced = matchMedia('(prefers-reduced-motion: reduce)').matches;
    window.scrollTo({ top: 0, behavior: reduced ? 'auto' : 'smooth' });
    this.brand().nativeElement.focus({ preventScroll: true });
  }

  protected dismissNotice(): void {
    this.noticeDismissed.set(true);
  }

  protected toggleAccount(): void {
    if (this.accountOpen()) {
      this.closeAccount(false);
    } else {
      this.accountOpen.set(true);
    }
  }

  /** Closes the account menu; Escape returns focus to its button (a disclosure, not a modal). */
  protected closeAccount(returnFocus: boolean): void {
    if (!this.accountOpen()) {
      return;
    }
    this.accountOpen.set(false);
    if (returnFocus) {
      this.accountButton()?.nativeElement.focus();
    }
  }

  /** Focus left the account menu and its button (Tab past the last item): it closes. */
  protected accountFocusOut(event: FocusEvent): void {
    const next = event.relatedTarget as Node | null;
    if (next && !this.accountMenu()?.nativeElement.contains(next)) {
      this.closeAccount(false);
    }
  }

  /** A click anywhere outside the account menu closes it. */
  protected documentClick(event: MouseEvent): void {
    if (this.accountOpen() && !this.accountMenu()?.nativeElement.contains(event.target as Node)) {
      this.closeAccount(false);
    }
  }

  protected async signOut(): Promise<void> {
    this.accountOpen.set(false);
    this.signingOut.set(true);
    try {
      await this.session.signOut();
      this.noticeDismissed.set(false);
      this.justSignedOut.set(true);
    } finally {
      this.signingOut.set(false);
    }
  }

  protected openMenu(): void {
    openSheet(this.menu().nativeElement, this.menuButton().nativeElement);
    this.menuOpen.set(true);
  }
}
