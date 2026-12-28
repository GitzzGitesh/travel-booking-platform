import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  inject,
  output,
  viewChild,
} from '@angular/core';
import { easeSmooth, runMotion } from './motion';

/** From the left of the logo, low, up into its suitcase (100 x 48 box; the logo spans x 64-186, y 4-44). */
const route = 'M4 40 C24 40 40 14 62 12 S84 16 94 18';

/**
 * Under 768px the logo sits near the window's left edge, so the box's left part (x 0-56) would be off screen: a short
 * climb from just left of the logo's foot instead, so the whole flight stays in view.
 */
const narrowRoute = 'M58 46 C62 34 70 22 80 18 S90 17 94 18';

function narrowWindow(): boolean {
  return typeof matchMedia === 'function' && matchMedia('(max-width: 767.98px)').matches;
}

const plane =
  'M17.8 19.2 16 11l3.5-3.5C21 6 21.5 4 21 3c-1-.5-3 0-4.5 1.5L13 8 4.8 6.2c-.5-.1-.9.1-1.1.5l-.3.5c-.2.5-.1 1 .3 1.3L9 12l-2 3H4l-1 1 3 2 2 3 1-1v-3l3-2 3.5 5.3c.3.4.8.5 1.3.3l.5-.2c.4-.3.6-.7.5-1.2z';

/**
 * The first visit's logo intro (app.ts decides when; GSAP, ui/motion.ts, ADR 0041): a small plane flies a dotted path
 * into the logo's suitcase, the path fades and the logo gives one small pulse, in 1.1s (0.8s and no pulse on phones and
 * coarse pointers). Decorative (aria-hidden) and click-through, beside the logo, which never hides or moves away; the
 * page under it is never held back. `done` fires when it has played, or at once if it cannot play (reduced motion, no
 * GSAP), so it never stays on screen. Styles: styles.css.
 */
@Component({
  selector: 'app-intro-flight',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { 'aria-hidden': 'true' },
  template: `
    <svg viewBox="0 0 100 48" preserveAspectRatio="xMinYMid meet" focusable="false">
      <defs>
        <mask id="intro-mask" maskUnits="userSpaceOnUse" x="0" y="0" width="100" height="48">
          <path
            #reveal
            class="intro-reveal"
            [attr.d]="route"
            pathLength="1"
            stroke-dashoffset="1"
          />
        </mask>
      </defs>
      <path #dots class="intro-dots" [attr.d]="route" mask="url(#intro-mask)" />
      <g #plane [attr.transform]="start">
        <g #body class="intro-plane" opacity="0">
          <path [attr.d]="planeShape" transform="scale(0.5) translate(-12 -12)" />
        </g>
      </g>
    </svg>
  `,
})
export class IntroFlight {
  readonly done = output<void>();

  protected readonly route = narrowWindow() ? narrowRoute : route;
  protected readonly start = this.route === narrowRoute ? 'translate(58 46)' : 'translate(4 40)';
  protected readonly planeShape = plane;

  private readonly reveal = viewChild.required<ElementRef<SVGPathElement>>('reveal');
  private readonly dots = viewChild.required<ElementRef<SVGPathElement>>('dots');
  private readonly planeGroup = viewChild.required<ElementRef<SVGGElement>>('plane');
  private readonly body = viewChild.required<ElementRef<SVGGElement>>('body');

  constructor() {
    const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    const destroyRef = inject(DestroyRef);
    let finished = false;
    const finish = (): void => {
      if (!finished) {
        finished = true;
        this.done.emit();
      }
    };

    afterNextRender(() => {
      // Never left on screen: if GSAP does not run the timeline within 2s (failed load, reduced motion), it goes.
      const fallback = setTimeout(finish, 2000);
      destroyRef.onDestroy(() => clearTimeout(fallback));

      runMotion(host, destroyRef, ({ gsap }, { lite }) => {
        const reveal = this.reveal().nativeElement;
        const dots = this.dots().nativeElement;
        const planeGroup = this.planeGroup().nativeElement;
        const body = this.body().nativeElement;
        const logo = host.parentElement?.querySelector('.logo') ?? null;
        const length = dots.getTotalLength();
        const travel = lite ? 0.5 : 0.7;

        // The plane follows the eased progress of the line it draws, nose along the path (the icon points at -45deg).
        const flight = { progress: 0 };
        const place = (): void => {
          const at = flight.progress * length;
          const point = dots.getPointAtLength(at);
          const ahead = dots.getPointAtLength(Math.min(length, at + 1));
          const angle = (Math.atan2(ahead.y - point.y, ahead.x - point.x) * 180) / Math.PI + 45;
          planeGroup.setAttribute('transform', `translate(${point.x} ${point.y}) rotate(${angle})`);
          reveal.setAttribute('stroke-dashoffset', String(1 - flight.progress));
        };

        const timeline = gsap.timeline({ defaults: { ease: easeSmooth }, onComplete: finish });
        timeline
          .set(body, { opacity: 1, scale: 1, svgOrigin: '0 0' }, 0)
          .to(flight, { progress: 1, duration: travel, ease: 'power2.inOut', onUpdate: place }, 0)
          // It lands "into" the suitcase: smaller and gone just as it arrives.
          .to(body, { scale: 0.5, opacity: 0, duration: 0.25 }, travel - 0.15)
          .to(dots, { opacity: 0, duration: 0.3, ease: 'power2.out' }, travel);
        if (!lite && logo) {
          timeline.fromTo(
            logo,
            { scale: 1 },
            {
              scale: 1.04,
              duration: 0.15,
              yoyo: true,
              repeat: 1,
              ease: 'power2.out',
              clearProps: 'transform',
            },
            travel + 0.1,
          );
        }
      });
    });
  }
}
