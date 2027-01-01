import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/**
 * Decorative: a dotted route line with a small plane, in the middle, or flying along it while a search runs. The
 * journey itself (codes, times, stops) is always written beside it.
 */
@Component({
  selector: 'app-route-line',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { 'aria-hidden': 'true', '[class.flying]': 'flying()' },
  template: `<span class="dots"></span><span class="glide"><span class="plane"></span></span>`,
  styles: `
    :host {
      position: relative;
      display: block;
      width: 100%;
      height: 1.5rem;
      overflow: hidden;
      color: var(--color-accent-text);
    }
    .dots {
      position: absolute;
      inset: 0;
      background: radial-gradient(circle, var(--color-brand-line) 1.5px, transparent 1.75px) 0 50% /
        8px 8px repeat-x;
    }
    .glide {
      position: absolute;
      inset: 0;
      display: grid;
      place-items: center;
    }
    .plane {
      width: 1.5rem;
      height: 1.5rem;
      background: currentColor;
      -webkit-mask: var(--icon-plane) center / 1.25rem no-repeat;
      mask: var(--icon-plane) center / 1.25rem no-repeat;
      /* The drawn plane points up and to the right: turned, it flies level. */
      transform: rotate(45deg);
    }
    :host(.flying) .glide {
      justify-items: start;
      animation: glide 1.8s var(--ease-in-out) infinite;
    }
    @keyframes glide {
      0% {
        opacity: 0;
        transform: translateX(0);
      }
      12%,
      88% {
        opacity: 1;
      }
      100% {
        opacity: 0;
        transform: translateX(calc(100% - 1.5rem));
      }
    }
    @media (prefers-reduced-motion: reduce) {
      :host(.flying) .glide {
        justify-items: center;
        animation: none;
      }
    }
  `,
})
export class RouteLine {
  readonly flying = input(false);
}
