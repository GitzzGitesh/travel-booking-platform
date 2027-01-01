import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  afterNextRender,
  computed,
  inject,
  input,
  signal,
} from '@angular/core';

/** "14:05", or "1:02:09" from an hour on. */
export function clock(seconds: number): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  const hours = Math.floor(seconds / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  return `${hours ? `${hours}:${pad(minutes)}` : minutes}:${pad(seconds % 60)}`;
}

/**
 * How long the offer's price still stands: the server's own expiry (`offerExpiresAt`), counted down beside a ring. Only
 * shown: the server decides at payment whether the offer can still be booked, and nothing here stops the customer.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  selector: 'app-hold-timer',
  template: `
    @if (left(); as left) {
      <span class="hold" role="timer" [class.soon]="left < 120">
        <svg viewBox="0 0 40 40" aria-hidden="true">
          <circle class="track" cx="20" cy="20" r="17" />
          <circle class="left" cx="20" cy="20" r="17" pathLength="1" [style.--gone]="gone()" />
        </svg>
        <span class="tabular">{{ clock(left) }}</span>
      </span>
    } @else if (left() === 0) {
      <span class="ended" role="status"
        >This price is no longer held. You may need to search again.</span
      >
    }
  `,
  styles: `
    .hold {
      display: inline-flex;
      align-items: center;
      gap: var(--space-2);
      font-size: var(--text-lg);
      font-weight: 700;
      font-variant-numeric: tabular-nums;
    }
    svg {
      width: 2rem;
      height: 2rem;
      transform: rotate(-90deg);
    }
    circle {
      fill: none;
      stroke: var(--color-line);
      stroke-width: 4;
    }
    .left {
      stroke: var(--color-brand);
      stroke-linecap: round;
      stroke-dasharray: 1;
      stroke-dashoffset: var(--gone);
    }
    .soon {
      color: var(--color-danger);
    }
    .soon .left {
      stroke: var(--color-danger);
    }
    .ended {
      font-size: var(--text-sm);
      font-weight: 500;
      color: var(--color-muted);
    }
  `,
})
export class HoldTimer {
  /** When the offer expires, and when its order was made (the ring's full circle). */
  readonly until = input.required<string>();
  readonly since = input.required<string>();

  protected readonly clock = clock;
  private readonly now = signal<number | null>(null);
  protected readonly left = computed(() => {
    const now = this.now();
    return now === null
      ? null
      : Math.max(0, Math.round((new Date(this.until()).getTime() - now) / 1000));
  });
  protected readonly gone = computed(() => {
    const whole = (new Date(this.until()).getTime() - new Date(this.since()).getTime()) / 1000;
    return whole > 0 ? Math.min(1, Math.max(0, 1 - (this.left() ?? 0) / whole)) : 1;
  });

  constructor() {
    const destroyRef = inject(DestroyRef);
    afterNextRender(() => {
      this.now.set(Date.now());
      const tick = setInterval(() => {
        this.now.set(Date.now());
        if (this.left() === 0) {
          clearInterval(tick);
        }
      }, 1000);
      destroyRef.onDestroy(() => clearInterval(tick));
    });
  }
}
