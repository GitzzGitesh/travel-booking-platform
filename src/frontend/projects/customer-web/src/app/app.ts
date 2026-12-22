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
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter, map } from 'rxjs';
import { CustomerSession } from './customer-session';
import { SiteFooter } from './site-footer/site-footer';
import { closeOnBackdropClick, openSheet } from './ui/dialog';

/** The pages that open on the search hero, whose photograph runs under the header. */
const heroPaths = new Set(['/', '/hotels']);

/** How far the page scrolls before the header turns solid and shows the products. */
const scrolledAfter = 24;

@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, RouterLinkActive, RouterOutlet, SiteFooter],
  selector: 'app-root',
  styleUrl: './app.css',
  templateUrl: './app.html',
})
export class App {
  /** Products shown as coming soon: navigation placeholders only, with no routes behind them (none today). */
  protected readonly comingSoon: readonly string[] = [];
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
    });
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
