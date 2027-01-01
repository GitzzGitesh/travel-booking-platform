import { Component, effect, input, signal, untracked } from '@angular/core';

/** One flight of the plane across its lane, and how long the check stays (search-button.css uses the same times). */
export const flightMs = 900;
export const checkMs = 600;

/**
 * Presentation only: what the search button draws. Idle, it is an icon and its label; while the search runs, a small
 * plane flies beside "Searching..."; once results are in, the plane lands and becomes a check for a moment. The plane
 * always finishes its flight, so a fast search does not flicker, but nothing waits for it: the results, the button's
 * `disabled` and its `aria-busy` follow the search itself. The accessible name stays the label throughout.
 */
@Component({
  selector: 'button[appSearchButton]',
  templateUrl: './search-button.html',
  styleUrl: './search-button.css',
  host: {
    '[attr.data-phase]': 'phase()',
    '(pointerdown)': 'pressed($event)',
    '(click)': 'clicked($event)',
  },
})
export class SearchButton {
  readonly label = input.required<string>();
  readonly busy = input(false);
  /** The search ended with results, rather than an error. */
  readonly found = input(false);

  protected readonly dots = [0, 1, 2, 3, 4];
  protected readonly phase = signal<'idle' | 'searching' | 'found'>('idle');
  /** The latest press only; a new id draws a new ripple. */
  protected readonly presses = signal<readonly { id: number; x: number; y: number }[]>([]);

  private searchingSince = 0;
  private pressId = 0;

  constructor() {
    effect((onCleanup) => {
      const busy = this.busy();
      const found = this.found();
      if (busy) {
        this.searchingSince = performance.now();
        this.phase.set('searching');
        return;
      }
      if (!found || untracked(this.phase) !== 'searching') {
        this.phase.set('idle');
        return;
      }
      // A flight that has only just ended counts as landed: no second one for the sake of a few milliseconds.
      const flown = performance.now() - this.searchingSince;
      const intoFlight = flown % flightMs;
      const landsIn = flown >= flightMs && intoFlight < 200 ? 0 : flightMs - intoFlight;
      const landed = setTimeout(() => this.phase.set('found'), landsIn);
      const done = setTimeout(() => this.phase.set('idle'), landsIn + checkMs);
      onCleanup(() => {
        clearTimeout(landed);
        clearTimeout(done);
      });
    });
  }

  protected pressed(event: PointerEvent): void {
    const box = (event.currentTarget as HTMLElement).getBoundingClientRect();
    this.ripple(event.clientX - box.left, event.clientY - box.top);
  }

  /** From the keyboard there is no point to start from: the ripple opens from the middle. */
  protected clicked(event: MouseEvent): void {
    if (event.detail === 0) {
      const button = event.currentTarget as HTMLElement;
      this.ripple(button.offsetWidth / 2, button.offsetHeight / 2);
    }
  }

  private ripple(x: number, y: number): void {
    this.pressId += 1;
    this.presses.set([{ id: this.pressId, x, y }]);
  }
}
