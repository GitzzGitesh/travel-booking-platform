import { TestBed } from '@angular/core/testing';
import { Component } from '@angular/core';
import { provideRouter, Router } from '@angular/router';
import { App } from './app';
import { installDialogShim } from './ui/dialog.testing';

@Component({ template: '' })
class Blank {}

describe('App', () => {
  beforeEach(async () => {
    installDialogShim();
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [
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
