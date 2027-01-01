import { ChangeDetectionStrategy, Component } from '@angular/core';

/** Fixed places, never random, so each visit and each test draws the same: [across %, drift px, delay ms, turn deg]. */
const pieces = Array.from({ length: 22 }, (_, i) => ({
  x: 6 + ((i * 41) % 89),
  drift: ((i * 37) % 90) - 45,
  delay: (i * 53) % 420,
  turn: 180 + ((i * 97) % 360),
  tone: i % 3,
}));

/** Decorative: a small handful of confetti that falls once behind the success mark. Nothing under reduced motion. */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  selector: 'app-confetti',
  host: { 'aria-hidden': 'true' },
  template: `
    @for (piece of pieces; track $index) {
      <span
        [attr.data-tone]="piece.tone"
        [style.left.%]="piece.x"
        [style.--drift.px]="piece.drift"
        [style.--turn.deg]="piece.turn"
        [style.animation-delay.ms]="piece.delay"
      ></span>
    }
  `,
  styles: `
    :host {
      position: absolute;
      inset: 0;
      overflow: hidden;
      border-radius: inherit;
      pointer-events: none;
    }
    span {
      position: absolute;
      top: -12px;
      width: 7px;
      height: 11px;
      border-radius: 2px;
      background: var(--color-brand);
      opacity: 0;
      animation: confetti-fall 1900ms cubic-bezier(0.3, 0.5, 0.6, 1) forwards;
    }
    span[data-tone='1'] {
      background: var(--color-success);
    }
    span[data-tone='2'] {
      background: var(--color-brand-line);
    }
    @keyframes confetti-fall {
      0% {
        opacity: 0;
        transform: translate(0, 0);
      }
      12% {
        opacity: 1;
      }
      70% {
        opacity: 0.9;
      }
      100% {
        opacity: 0;
        transform: translate(var(--drift), 260px) rotate(var(--turn));
      }
    }
    @media (prefers-reduced-motion: reduce) {
      :host {
        display: none;
      }
    }
  `,
})
export class Confetti {
  protected readonly pieces = pieces;
}
