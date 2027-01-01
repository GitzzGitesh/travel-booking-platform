import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  inject,
  output,
} from '@angular/core';
import { runMotion } from './motion';

/** The story, in seconds from the first paint; with its 0.2s exit the whole takes 3.6 (public/intro-gate.js enforces it). */
const total = 3.4;
/** GSAP arriving later than this leaves too little time to tell the story: the page simply shows. */
const latestStart = 1.5;

/**
 * The home page's intro (ADR 0055): above the clouds, through an aircraft window, into the page. public/intro-gate.js
 * decides before the first paint whether it shows, and ends it on any click, key, wheel or swipe; this component only
 * draws it and runs the GSAP timeline. Decorative (aria-hidden): the page beneath is in the document all along, for
 * assistive technology and search engines. Transform and opacity only.
 */
@Component({
  selector: 'app-cinematic-intro',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { 'aria-hidden': 'true' },
  templateUrl: './cinematic-intro.html',
  styleUrl: './cinematic-intro.css',
})
export class CinematicIntro {
  /** It has ended, or never showed on this visit: the element can go. */
  readonly done = output<void>();

  protected readonly first = [
    ...['See', 'the', 'world', 'from', 'a'].map((text) => ({ text, accent: false })),
    { text: 'different', accent: true },
    { text: 'altitude.', accent: false },
  ];

  constructor() {
    const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    const destroyRef = inject(DestroyRef);

    afterNextRender(() => {
      const root = document.documentElement;
      if (root.getAttribute('data-intro') !== 'on') {
        this.done.emit();
        return;
      }
      let stop: (() => void) | undefined;
      const ended = (): void => {
        stop?.();
        // After the 180ms fade (cinematic-intro.css).
        setTimeout(() => this.done.emit(), 200);
      };
      document.addEventListener('ahlan-intro-end', ended, { once: true });
      destroyRef.onDestroy(() => document.removeEventListener('ahlan-intro-end', ended));
      const finish = (): boolean => document.dispatchEvent(new Event('ahlan-intro-finished'));

      runMotion(host, destroyRef, ({ gsap }) => {
        const elapsed =
          (performance.now() - Number(root.getAttribute('data-intro-start') ?? 0)) / 1000;
        if (root.getAttribute('data-intro') !== 'on') {
          return;
        }
        if (elapsed > latestStart) {
          finish();
          return;
        }
        root.setAttribute('data-intro-playing', '');
        const find = (selector: string): Element[] => [...host.querySelectorAll(selector)];
        // The page itself, arriving in this order as the window is passed.
        const page = ['.site-header', '.product-tabs', '.search.card', '.suggestions'].flatMap(
          (selector) => [...document.querySelectorAll(selector)].slice(0, 1),
        );

        const story = gsap.timeline({ onComplete: finish });
        // 1. Above the clouds.
        story
          .fromTo(find('.sky'), { scale: 1.02 }, { scale: 1.12, duration: 2.4, ease: 'none' }, 0)
          .to(find('.top'), { opacity: 1, duration: 0.5, ease: 'power2.out' }, 0)
          .fromTo(
            find('.first span'),
            { opacity: 0, y: 14 },
            { opacity: 1, y: 0, duration: 0.5, stagger: 0.08, ease: 'power3.out' },
            0.05,
          )
          // 2. The cabin window.
          .to(find('.first'), { opacity: 0, duration: 0.22, ease: 'none' }, 1.1)
          .fromTo(
            find('.frame'),
            { opacity: 0, scale: 0.35 },
            { opacity: 1, scale: 1, duration: 0.7, ease: 'power3.out' },
            1.2,
          )
          .fromTo(find('.wall'), { opacity: 0 }, { opacity: 1, duration: 0.5, ease: 'none' }, 1.35)
          .fromTo(
            find('.second'),
            { opacity: 0, y: 10 },
            { opacity: 1, y: 0, duration: 0.45, ease: 'power2.out' },
            1.5,
          )
          // 3. Through it.
          .to(find('.second, .top'), { opacity: 0, duration: 0.25, ease: 'power2.in' }, 2.35)
          .to(find('.window'), { scale: 5, duration: 0.8, ease: 'power2.in' }, 2.4)
          .to(find('.window'), { opacity: 0, duration: 0.3, ease: 'none' }, 2.85)
          .to(find('.sky'), { scale: 1.9, duration: 0.95, ease: 'power2.in' }, 2.4)
          .fromTo(
            find('.puff'),
            { opacity: 0, scale: 0.5 },
            { opacity: 0.95, scale: 1.8, duration: 0.45, stagger: 0.07, ease: 'power1.in' },
            2.5,
          )
          .to(
            find('.puff'),
            { opacity: 0, scale: 3.4, duration: 0.4, stagger: 0.07, ease: 'power1.out' },
            2.95,
          )
          .to(find('.cover'), { opacity: 0, duration: 0.45, ease: 'power1.inOut' }, 2.95)
          .from(page, { opacity: 0, y: 24, duration: 0.42, stagger: 0.06, ease: 'power3.out' }, 3);
        // Loading took part of the time: the rest plays a little faster, so the whole never passes its time.
        story.timeScale(story.duration() / (total - elapsed));
        // Skipped or finished, the page is left exactly as it was: no inline style of ours stays on it.
        stop = () => {
          story.kill();
          gsap.set(page, { clearProps: 'opacity,transform,translate,rotate,scale' });
        };
      });
    });
  }
}
