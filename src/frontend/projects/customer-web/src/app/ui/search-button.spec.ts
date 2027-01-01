import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { checkMs, flightMs, SearchButton } from './search-button';

@Component({
  imports: [SearchButton],
  template: `<button
    appSearchButton
    label="Search flights"
    [busy]="busy()"
    [found]="found()"
  ></button>`,
})
class Host {
  readonly busy = signal(false);
  readonly found = signal(false);
}

describe('SearchButton', () => {
  function create() {
    const fixture = TestBed.createComponent(Host);
    fixture.detectChanges();
    const button = (fixture.nativeElement as HTMLElement).querySelector('button')!;
    return { fixture, button, host: fixture.componentInstance };
  }

  beforeEach(() => vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'performance'] }));
  afterEach(() => vi.useRealTimers());

  it('lands the plane, shows the check, then returns to normal', () => {
    const { fixture, button, host } = create();
    expect(button.dataset['phase']).toBe('idle');

    host.busy.set(true);
    fixture.detectChanges();
    expect(button.dataset['phase']).toBe('searching');

    vi.advanceTimersByTime(100);
    host.busy.set(false);
    host.found.set(true);
    fixture.detectChanges();
    expect(button.dataset['phase']).toBe('searching');

    vi.advanceTimersByTime(flightMs - 100);
    fixture.detectChanges();
    expect(button.dataset['phase']).toBe('found');

    vi.advanceTimersByTime(checkMs);
    fixture.detectChanges();
    expect(button.dataset['phase']).toBe('idle');
  });

  it('shows no check when the search fails', () => {
    const { fixture, button, host } = create();
    host.busy.set(true);
    fixture.detectChanges();
    host.busy.set(false);
    fixture.detectChanges();
    expect(button.dataset['phase']).toBe('idle');
  });

  it('keeps its name while searching', () => {
    const { fixture, button, host } = create();
    host.busy.set(true);
    fixture.detectChanges();
    const name = [...button.children].filter((c) => c.getAttribute('aria-hidden') !== 'true');
    expect(name.map((c) => c.textContent)).toEqual(['Search flights']);
  });

  it('draws one ripple per press, from the point pressed', () => {
    const { fixture, button } = create();
    for (const clientX of [10, 30]) {
      button.dispatchEvent(new MouseEvent('pointerdown', { clientX, clientY: 5 }));
      fixture.detectChanges();
    }
    const ripples = button.querySelectorAll<HTMLElement>('.ripple');
    expect(ripples.length).toBe(1);
    expect(ripples[0].style.left).toBe('30px');
  });
});
