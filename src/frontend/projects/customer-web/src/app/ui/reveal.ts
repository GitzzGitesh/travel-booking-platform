import { DestroyRef, Directive, ElementRef, afterNextRender, inject, input } from '@angular/core';
import { belowTheFold, easeSmooth, refreshScrollTriggers, runMotion } from './motion';

/**
 * Scroll reveal for the home page's photo cards (offers and destinations), with GSAP's ScrollTrigger (ui/motion.ts, ADR
 * 0041): a card still below the fold once the page has hydrated waits hidden, then fades and rises into place as it
 * scrolls into view, a step behind the card before it in its row, while its photograph (appRevealPhoto) is uncovered
 * from the foot and settles from a slight zoom. Browser-only, after hydration (and after Back restores the scroll): the server's HTML, a page without
 * JavaScript, and a failed load show every card at once, and a card already in view (or scrolled past) is never hidden.
 * Phones, coarse pointers and Save-Data get a shorter fade and rise without the clip; reduced motion hides nothing.
 */
@Directive({ selector: '[appReveal]' })
export class Reveal {
  /** The card's place in its list, for the stagger (a row holds four). */
  readonly appReveal = input<number | ''>(0);
  /** The photograph inside the card that the clip reveals, as a selector (none: the card only fades and rises). */
  readonly appRevealPhoto = input<string>('');

  constructor() {
    const element = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    const destroyRef = inject(DestroyRef);

    afterNextRender(() => {
      // Cards added or removed (an offer filter) move the cards under them: their triggers are measured again.
      refreshScrollTriggers();
      destroyRef.onDestroy(refreshScrollTriggers);

      runMotion(
        element,
        destroyRef,
        ({ gsap }, { lite }) => {
          if (!belowTheFold(element)) {
            return;
          }
          const selector = this.appRevealPhoto();
          const photo = !lite && selector ? element.querySelector(selector) : null;
          const delay = ((Number(this.appReveal()) || 0) % 4) * (lite ? 0.04 : 0.06);

          element.dataset['reveal'] = ''; // styles.css: printed pages show the card whatever its state
          gsap.set(element, { opacity: 0, y: lite ? 16 : 24 });
          if (photo) {
            gsap.set(photo, { clipPath: 'inset(100% 0% 0% 0%)', scale: 1.12 });
          }

          // One paused-until-in-view timeline, created inside the component's gsap.context so its revert kills it.
          const timeline = gsap.timeline({
            delay,
            scrollTrigger: { trigger: element, start: 'top 92%', once: true },
            onComplete: () => delete element.dataset['reveal'],
          });
          timeline.to(
            element,
            {
              opacity: 1,
              y: 0,
              duration: lite ? 0.4 : 0.5,
              ease: easeSmooth,
              clearProps: 'opacity,transform',
            },
            0,
          );
          if (photo) {
            // Clearing the transform hands the photograph back to the hover zoom (.lift, the CSS scale property).
            timeline.to(
              photo,
              {
                clipPath: 'inset(0% 0% 0% 0%)',
                scale: 1,
                duration: 0.6,
                ease: easeSmooth,
                clearProps: 'clipPath,transform',
              },
              0,
            );
          }
        },
        { afterScroll: true },
      );
    });
  }
}
