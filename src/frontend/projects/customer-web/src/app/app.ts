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
import { CustomerSession } from './customer-session';
import { SiteFooter } from './site-footer/site-footer';
import { closeOnBackdropClick, openSheet } from './ui/dialog';
import { IntroFlight } from './ui/intro-flight';
import { loadGsap, motionProfile } from './ui/motion';

/** The pages that open on the search hero, whose photograph runs under the header. */
const heroPaths = new Set(['/', '/hotels']);

/** How far the page scrolls before the header turns solid and shows the products. */
const scrolledAfter = 24;

/** Set in this browser once the logo intro has played: it plays on the first visit only. */
const introPlayed = 'ahlan.intro.v1';
/** An intro that could only start later than this after the page began loading is worse than none. */
const introLatest = 2500;

@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IntroFlight, RouterLink, RouterLinkActive, RouterOutlet, SiteFooter],
  selector: 'app-root',
  styleUrl: './app.css',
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

  private readonly menu = viewChild.required<ElementRef<HTMLDialogElement>>('menu');
  private readonly menuButton = viewChild.required<ElementRef<HTMLButtonElement>>('menuButton');
  private readonly brand = viewChild.required<ElementRef<HTMLAnchorElement>>('brand');

  private readonly path = toSignal(
    this.router.events.pipe(
      filter((event) => event instanceof NavigationEnd),
      map((event) => event.urlAfterRedirects.split(/[?#]/)[0]),
    ),
    // The real address from the start: before the first navigation ends the router still says '/', which would turn
    // the header see-through on any page while the app hydrates.
    { initialValue: inject(Location).path().split(/[?#]/)[0] || '/' },
  );

  /** The first visit's logo intro (ui/intro-flight.ts): browser-only, so never in the server-side render. */
  protected readonly introOn = signal(false);

  /** Set in the browser only: the server-side render is always at the top of the page. */
  protected readonly scrolled = signal(false);

  /** At the top of a search page the header is see-through over the hero photograph. */
  protected readonly overHero = computed(() => heroPaths.has(this.path()) && !this.scrolled());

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
      const onScroll = (): void => this.scrolled.set(window.scrollY > scrolledAfter);
      window.addEventListener('scroll', onScroll, { passive: true });
      onScroll();

      destroyRef.onDestroy(() => window.removeEventListener('scroll', onScroll));

      // Presentation only: the search hero's load motion plays on the document's first page alone (styles.css).
      const navigated = this.router.events
        .pipe(first((event) => event instanceof NavigationStart && event.id > 1))
        .subscribe(() => document.documentElement.setAttribute('data-navigated', ''));
      destroyRef.onDestroy(() => navigated.unsubscribe());

      // Presentation only (ADR 0041): the logo intro, on a first visit at the top of a visible page, never under reduced
      // motion or Save-Data, and only if GSAP is ready in time. It never covers the page or holds it back: GSAP is only
      // requested once the first page has loaded (its lazy chunks are in and it is being hydrated), so the motion
      // library never competes with the page itself for the network or the main thread.
      if (this.introWanted()) {
        const startIntro = (): void => {
          void loadGsap().then((motion) => {
            if (motion && performance.now() < introLatest && window.scrollY === 0) {
              this.introOn.set(true);
            }
          });
        };
        if (this.router.navigated) {
          startIntro();
        } else {
          const firstPage = this.router.events
            .pipe(first((event) => event instanceof NavigationEnd))
            .subscribe(startIntro);
          destroyRef.onDestroy(() => firstPage.unsubscribe());
        }
      }
    });
  }

  /** The intro has played (or could not): it is not shown again in this browser. */
  protected introDone(): void {
    this.introOn.set(false);
    try {
      localStorage.setItem(introPlayed, '1');
    } catch {
      // Storage refused: the next visit cannot tell and skips the intro (introWanted).
    }
  }

  private introWanted(): boolean {
    const { reduced, saveData } = motionProfile();
    if (reduced || saveData || window.scrollY !== 0 || document.visibilityState !== 'visible') {
      return false;
    }
    try {
      return localStorage.getItem(introPlayed) === null;
    } catch {
      return false; // storage errors count as a repeat visit
    }
  }

  /** The server runs the sign-in (ADR 0028) and brings the customer back to this page. */
  protected signIn(): void {
    void this.session.signIn(this.router.url);
  }

  protected async signOut(): Promise<void> {
    this.signingOut.set(true);
    try {
      await this.session.signOut();
    } finally {
      this.signingOut.set(false);
    }
  }

  protected openMenu(): void {
    openSheet(this.menu().nativeElement, this.menuButton().nativeElement);
    this.menuOpen.set(true);
  }
}
