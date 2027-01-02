import { TestBed } from '@angular/core/testing';
import { Component, computed, signal } from '@angular/core';
import { provideRouter, Router } from '@angular/router';
import { App } from './app';
import { Notices } from './account/notices';
import { CustomerSession } from './customer-session';
import { installDialogShim } from './ui/dialog.testing';

@Component({ template: '' })
class Blank {}

describe('App', () => {
  beforeEach(async () => {
    installDialogShim();
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [
        // The bell reads its notices itself (account-lists.spec.ts).
        { provide: Notices, useValue: { unread: signal(2), load: () => Promise.resolve() } },
        provideRouter([
          { path: '', component: Blank },
          { path: 'hotels', component: Blank },
          { path: 'trips', component: Blank },
        ]),
      ],
    }).compileComponents();
  });

  it('renders the shell landmarks', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('header .brand')?.getAttribute('href')).toBe('/');
    expect(element.querySelector('main#main-content router-outlet')).not.toBeNull();
    expect(element.querySelector('a.skip-link')?.getAttribute('href')).toBe('#main-content');
  });

  it('links Flights, Hotels (ADR 0030) and My trips once scrolled, with nothing left as coming soon', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;
    const links = (): string[][] =>
      [...element.querySelectorAll('.primary-nav a')].map((a) => [
        a.textContent!.replace(/\s+/g, ' ').trim(),
        a.getAttribute('href')!,
      ]);

    // At the top of the home page the header is over the hero, whose switch offers the products.
    expect(element.querySelector('.site-header')!.classList).toContain('over-hero');
    expect(links()).toEqual([['My trips Manage your bookings', '/trips']]);

    Object.defineProperty(window, 'scrollY', { configurable: true, value: 200 });
    try {
      window.dispatchEvent(new Event('scroll'));
      await fixture.whenStable();

      expect(element.querySelector('.site-header')!.classList).not.toContain('over-hero');
      expect(element.querySelector('.primary-nav')!.textContent).not.toContain('Soon');
      expect(links()).toEqual([
        ['Flights', '/'],
        ['Hotels', '/hotels'],
        ['My trips Manage your bookings', '/trips'],
      ]);
    } finally {
      Object.defineProperty(window, 'scrollY', { configurable: true, value: 0 });
    }
  });

  it('keeps focus when a header product link opens a search page, where the header drops those links', async () => {
    const router = TestBed.inject(Router);
    const fixture = TestBed.createComponent(App);
    await router.navigateByUrl('/trips');
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;
    const hotels = [...element.querySelectorAll<HTMLAnchorElement>('.primary-nav .product a')].find(
      (a) => a.textContent?.trim() === 'Hotels',
    )!;
    hotels.focus();

    hotels.click();
    await fixture.whenStable();

    expect(router.url).toBe('/hotels');
    expect(element.querySelector('.site-header')!.classList).toContain('over-hero');
    expect(element.querySelector('.primary-nav .product')).toBeNull();
    expect(document.activeElement).toBe(element.querySelector('header .brand'));
  });

  it('opens the menu dialog from the menu button', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;
    const menuButton = element.querySelector<HTMLButtonElement>('.menu-button')!;

    expect(menuButton.getAttribute('aria-expanded')).toBe('false');
    menuButton.click();
    await fixture.whenStable();

    expect(element.querySelector('dialog#site-menu')?.hasAttribute('open')).toBe(true);
    expect(menuButton.getAttribute('aria-expanded')).toBe('true');

    element.querySelector<HTMLButtonElement>('dialog#site-menu .icon-btn')!.click();
    await fixture.whenStable();
    expect(menuButton.getAttribute('aria-expanded')).toBe('false');
  });
});

describe('App account menu and site notice (ADR 0052)', () => {
  type State = ReturnType<CustomerSession['state']>;
  let state: ReturnType<typeof signal<State>>;
  let signOut: ReturnType<typeof vi.fn>;

  async function open(initial: State, url = '/trips') {
    installDialogShim();
    state = signal<State>(initial);
    signOut = vi.fn(() => Promise.resolve());
    TestBed.configureTestingModule({
      imports: [App],
      providers: [
        // The bell reads its notices itself (account-lists.spec.ts).
        { provide: Notices, useValue: { unread: signal(2), load: () => Promise.resolve() } },
        provideRouter([
          { path: '', component: Blank },
          { path: 'hotels', component: Blank },
          { path: 'trips', component: Blank },
          { path: 'account', component: Blank },
          { path: 'sign-in', component: Blank },
        ]),
        {
          provide: CustomerSession,
          useValue: {
            state,
            signedIn: computed(() => state().kind === 'signed-in'),
            load: () => Promise.resolve(),
            signOut,
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(App);
    await TestBed.inject(Router).navigateByUrl(url);
    await fixture.whenStable();
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  it('Signed_out_the_header_links_to_the_sign_in_page_returning_here', async () => {
    const { element } = await open({ kind: 'signed-out' }, '/trips?tab=past');

    const link = element.querySelector<HTMLAnchorElement>('.actions a.sign-in')!;
    expect(link.textContent?.trim()).toBe('Sign in');
    expect(link.getAttribute('href')).toBe('/sign-in?returnUrl=%2Ftrips%3Ftab%3Dpast');
    expect(element.querySelector('.account-menu')).toBeNull();
  });

  it('On_the_sign_in_page_the_header_link_never_returns_to_it', async () => {
    const { element } = await open({ kind: 'signed-out' }, '/sign-in?returnUrl=%2Ftrips');

    expect(element.querySelector('.actions a.sign-in')?.getAttribute('href')).toBe('/sign-in');
  });

  it('Home_and_the_searches_keep_their_look_and_the_other_pages_take_the_design_system', async () => {
    for (const [url, pro] of [
      ['/', false],
      ['/?from=TUN&to=CDG', false],
      ['/hotels', false],
      ['/trips', true],
    ] as const) {
      TestBed.resetTestingModule();
      const { element } = await open({ kind: 'signed-out' }, url);
      expect(element.classList.contains('pro'), url).toBe(pro);
    }
  });

  it('Signed_in_the_account_menu_opens_closes_with_escape_and_signs_out', async () => {
    const { fixture, element } = await open({ kind: 'signed-in', customerId: 'cust-1' });
    const toggle = element.querySelector<HTMLButtonElement>('.account-menu > button')!;
    const list = element.querySelector<HTMLElement>('#account-menu-list')!;

    expect(toggle.textContent?.trim()).toBe('Account');
    expect(toggle.getAttribute('aria-controls')).toBe('account-menu-list');
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(list.hidden).toBe(true);

    toggle.click();
    await fixture.whenStable();
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(list.hidden).toBe(false);
    expect([...list.querySelectorAll('a, button')].map((e) => e.textContent?.trim())).toEqual([
      'My trips',
      'Account',
      'Wishlist',
      'Sign out',
    ]);
    expect(list.querySelector('a[href="/account"]')).not.toBeNull();

    // Keyboard: Escape closes it and focus returns to its button.
    list.querySelector<HTMLAnchorElement>('a')!.focus();
    list.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await fixture.whenStable();
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(toggle);

    // A click outside closes it too.
    toggle.click();
    await fixture.whenStable();
    document.body.click();
    await fixture.whenStable();
    expect(toggle.getAttribute('aria-expanded')).toBe('false');

    toggle.click();
    await fixture.whenStable();
    [...list.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Sign out')!.click();
    await fixture.whenStable();
    expect(signOut).toHaveBeenCalledOnce();

    // Signed out without leaving the page: the toast says so.
    state.set({ kind: 'signed-out' });
    await fixture.whenStable();
    expect(element.querySelector('.site-notice [role="status"]')?.textContent).toContain(
      'You are signed out.',
    );
  });

  it('Shows_the_expiry_notice_and_keeps_the_page (F-130)', async () => {
    const { fixture, element } = await open({ kind: 'signed-in', customerId: 'cust-1' });
    expect(element.querySelector('.site-notice')).toBeNull();

    state.set({ kind: 'signed-out', reason: 'expired' });
    await fixture.whenStable();

    const notice = element.querySelector('.site-notice [role="status"]')!;
    expect(notice.textContent).toContain('Your session ended. Sign in again.');
    expect(notice.querySelector('a')?.getAttribute('href')).toBe('/sign-in?returnUrl=%2Ftrips');
    expect(TestBed.inject(Router).url).toBe('/trips'); // the page is kept

    notice.querySelector<HTMLButtonElement>('button')!.click();
    await fixture.whenStable();
    expect(element.querySelector('.site-notice')).toBeNull();
  });

  it('Shows_the_signed_out_notice_after_a_federated_sign_out', async () => {
    const { element } = await open({ kind: 'signed-out' }, '/?signed-out=1');

    expect(element.querySelector('.site-notice')?.textContent).toContain('You are signed out.');
  });
});
