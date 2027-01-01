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

/** The longest wait for smooth frames before it plays, in milliseconds. */
const longestSettling = 700;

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
        if (root.getAttribute('data-intro') !== 'on') {
          return;
        }
        const find = (selector: string): Element[] => [...host.querySelectorAll(selector)];
        // The page itself arrives in this order; the header, with the logo, comes last.
        const page = ['.product-tabs', '.search.card', '.suggestions', '.site-header'].flatMap(
          (selector) => [...document.querySelectorAll(selector)].slice(0, 1),
        );
        const header = page.filter((element) => element.matches('.site-header'));
        const rest = page.filter((element) => !header.includes(element));

        // Each quote stands still for 1.4s. The second one's ends as the flight through the window gathers speed: its
        // first moments barely move, so the two overlap.
        const story = gsap.timeline({
          paused: true,
          defaults: { ease: 'power2.inOut' },
          onComplete: finish,
        });
        story
          // 1. Above the clouds: the line and the plane, then the words (0 to 1s), held to 2.4s.
          .fromTo(find('.sky'), { scale: 1.02 }, { scale: 1.14, duration: 3.4, ease: 'none' }, 0)
          .to(find('.mark'), { opacity: 1, duration: 0.45 }, 0)
          .fromTo(
            find('.word'),
            { opacity: 0, y: 16 },
            { opacity: 1, y: 0, duration: 0.46, stagger: 0.05 },
            0.24,
          )
          // 2. The cabin window (2.4 to 3.4s), its quote readable from 3s, held to 4.4s.
          .to(find('.first'), { opacity: 0, duration: 0.4 }, 2.3)
          .to(find('.outside'), { opacity: 1, duration: 0.8 }, 2.4)
          .fromTo(
            find('.outside'),
            { scale: 1.02 },
            { scale: 1.12, duration: 3, ease: 'none' },
            2.4,
          )
          .fromTo(find('.window'), { scale: 0.34 }, { scale: 0.5, duration: 1 }, 2.4)
          .to(find('.window'), { opacity: 1, duration: 0.5 }, 2.4)
          .to(find('.second'), { opacity: 1, duration: 0.5 }, 2.5)
          // 3. Through it (4.1 to 5.5s), clouds drifting past, and the page beneath.
          .to(find('.window'), { scale: 3.4, duration: 1.4 }, 4.1)
          .to(find('.second'), { opacity: 0, duration: 0.25 }, 4.4)
          .fromTo(
            find('.puff'),
            { opacity: 0, scale: 0.7 },
            { opacity: 0.9, scale: 1.5, duration: 0.5, stagger: 0.1 },
            4.3,
          )
          .to(find('.puff'), { opacity: 0, scale: 2.2, duration: 0.5, stagger: 0.1 }, 4.8)
          .to(find('.cover'), { opacity: 0, duration: 0.6 }, 4.7)
          .from(rest, { opacity: 0, y: 24, duration: 0.55, stagger: 0.12 }, 4.59)
          .from(header, { opacity: 0, duration: 0.55 }, 4.95);
        // Unseen, but drawn behind the still sky: the first drawing of these layers costs a few slow frames, and the story
        // starts once they are past. Its 5.5 seconds count from here, so a slow visit never shortens the reading time.
        gsap.set(find('.window, .outside'), { opacity: 0.004 });
        let frame = 0;
        let quick = 0;
        let began = 0;
        let last = 0;
        const settle = (now: number): void => {
          if (document.visibilityState !== 'visible') {
            // Loaded before it is shown (intro-gate.js): it plays when somebody is looking.
            frame = requestAnimationFrame(settle);
            return;
          }
          began ||= now;
          quick = now - last < 30 ? quick + 1 : 0;
          last = now;
          if (quick < 4 && now - began < longestSettling) {
            frame = requestAnimationFrame(settle);
            return;
          }
          document.dispatchEvent(new Event('ahlan-intro-playing'));
          story.play();
        };
        frame = requestAnimationFrame(settle);
        // Skipped or finished, the page is left exactly as it was: no inline style of ours stays on it.
        stop = () => {
          cancelAnimationFrame(frame);
          story.kill();
          gsap.set(page, { clearProps: 'opacity,transform,translate,rotate,scale' });
        };
      });
    });
  }
}
