import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  inject,
  viewChild,
} from '@angular/core';
import { belowTheFold, easeSmooth, runMotion } from './motion';

/** The route the dotted line follows, from the origin dot (left) to the plane (right), in a 1200 x 120 box. */
const route = 'M24 96 C260 96 340 24 600 40 S980 100 1176 24';

/** The plane icon (as in the header's Flights link), drawn 1.5 times larger around its centre. */
const plane =
  'M17.8 19.2 16 11l3.5-3.5C21 6 21.5 4 21 3c-1-.5-3 0-4.5 1.5L13 8 4.8 6.2c-.5-.1-.9.1-1.1.5l-.3.5c-.2.5-.1 1 .3 1.3L9 12l-2 3H4l-1 1 3 2 2 3 1-1v-3l3-2 3.5 5.3c.3.4.8.5 1.3.3l.5-.2c.4-.3.6-.7.5-1.2z';

/**
 * A decorative dotted flight path (aria-hidden) over the home page's destinations, which draws itself as the page
 * scrolls (GSAP ScrollTrigger, ui/motion.ts, ADR 0041), then the plane at its end appears. The dots are drawn by a mask
 * whose stroke is uncovered (a dotted dash pattern cannot itself be drawn by its dash offset). Without JavaScript,
 * during the server render, under reduced motion or if GSAP fails, the whole path and the plane show, still. Phones,
 * coarse pointers and Save-Data draw it once as it comes into view instead of following the scroll. A path already in
 * view when the page is ready stays drawn. Styles: styles.css.
 */
@Component({
  selector: 'app-flight-path',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { 'aria-hidden': 'true' },
  template: `
    <svg
      #svg
      class="flight-path"
      viewBox="0 0 1200 120"
      preserveAspectRatio="xMidYMid meet"
      aria-hidden="true"
      focusable="false"
    >
      <defs>
        <mask id="fp-mask" maskUnits="userSpaceOnUse" x="0" y="0" width="1200" height="120">
          <path #reveal class="fp-reveal" [attr.d]="route" pathLength="1" />
        </mask>
      </defs>
      <circle class="fp-origin" cx="24" cy="96" r="5" />
      <path class="fp-dots" [attr.d]="route" mask="url(#fp-mask)" />
      <!-- The icon's nose points up and to the right (-45deg); the path leaves at about -21deg. -->
      <g transform="translate(1176 24) rotate(24)">
        <g #plane class="fp-plane">
          <path [attr.d]="planeShape" transform="scale(1.5) translate(-12 -12)" />
        </g>
      </g>
    </svg>
  `,
})
export class FlightPath {
  protected readonly route = route;
  protected readonly planeShape = plane;

  private readonly svg = viewChild.required<ElementRef<SVGSVGElement>>('svg');
  private readonly reveal = viewChild.required<ElementRef<SVGPathElement>>('reveal');
  private readonly planeIcon = viewChild.required<ElementRef<SVGGElement>>('plane');

  constructor() {
    const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    const destroyRef = inject(DestroyRef);

    afterNextRender(() => {
      runMotion(
        host,
        destroyRef,
        ({ gsap }, { lite }) => {
          const svg = this.svg().nativeElement;
          // Already in view (a short window, Back to a scrolled page): it stays drawn, as the server rendered it.
          if (!belowTheFold(svg)) {
            return;
          }
          const reveal = this.reveal().nativeElement;
          const planeIcon = this.planeIcon().nativeElement;
          const timeline = gsap.timeline({
            scrollTrigger: lite
              ? { trigger: svg, start: 'top 90%', once: true }
              : { trigger: svg, start: 'top 85%', end: 'bottom 45%', scrub: 0.6 },
          });
          timeline
            .fromTo(
              reveal,
              { attr: { 'stroke-dashoffset': 1 } },
              {
                attr: { 'stroke-dashoffset': 0 },
                duration: lite ? 0.6 : 1,
                ease: lite ? 'power2.inOut' : 'none',
              },
              0,
            )
            .fromTo(
              planeIcon,
              { opacity: 0, scale: 0.6, svgOrigin: '0 0' },
              { opacity: 1, scale: 1, duration: lite ? 0.16 : 0.1, ease: easeSmooth },
              lite ? 0.6 : 0.9,
            );
        },
        { afterScroll: true },
      );
    });
  }
}
