import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { SharedPhoto } from './shared-photo';

describe('SharedPhoto', () => {
  const originalMatchMedia = window.matchMedia;
  const originalStart = document.startViewTransition;

  function card(): { link: HTMLAnchorElement; frame: HTMLElement } {
    const item = document.createElement('li');
    item.innerHTML = '<a href="/"><span class="place-photo"></span></a>';
    document.body.append(item);
    return {
      link: item.querySelector('a') as HTMLAnchorElement,
      frame: item.querySelector('.place-photo') as HTMLElement,
    };
  }

  function supportTransitions(reduced = false): void {
    document.startViewTransition = (() => undefined) as unknown as typeof originalStart;
    window.matchMedia = (query: string) =>
      ({
        matches: reduced && query === '(prefers-reduced-motion: reduce)',
      }) as unknown as MediaQueryList;
  }

  beforeEach(() => TestBed.configureTestingModule({ providers: [provideRouter([])] }));

  afterEach(() => {
    window.matchMedia = originalMatchMedia;
    document.startViewTransition = originalStart;
    document.body.innerHTML = '';
  });

  function markOn(link: HTMLAnchorElement, init: MouseEventInit = {}): SharedPhoto {
    const shared = TestBed.inject(SharedPhoto);
    link.addEventListener('click', (e) => shared.mark(e, '.place-photo'), { once: true });
    link.addEventListener('click', (e) => e.preventDefault(), { once: true });
    link.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, ...init }));
    return shared;
  }

  it('names the card photo frame for the coming transition, once', () => {
    supportTransitions();
    const { link, frame } = card();
    const shared = markOn(link);
    expect(frame.style.viewTransitionName).toBe('dest-photo');
    expect(shared.take()).toBe(frame);
    expect(shared.take()).toBeNull();
  });

  it('marks nothing without the View Transitions API', () => {
    document.startViewTransition = undefined as unknown as typeof originalStart;
    const { link, frame } = card();
    expect(markOn(link).take()).toBeNull();
    expect(frame.style.viewTransitionName).toBe('');
  });

  it('marks nothing under reduced motion or for a modified click', () => {
    supportTransitions(true);
    const first = card();
    expect(markOn(first.link).take()).toBeNull();

    supportTransitions();
    const second = card();
    expect(markOn(second.link, { ctrlKey: true }).take()).toBeNull();
    expect(second.frame.style.viewTransitionName).toBe('');
  });
});
