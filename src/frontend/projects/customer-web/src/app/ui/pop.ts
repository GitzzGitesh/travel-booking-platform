import { Directive, computed, input, signal } from '@angular/core';

/**
 * Presentation only (styles.css, the search card's fields): marks a field whose value was just chosen, so the value
 * pops in and a tick shows for a moment. `appPop` is the field's chosen value (null while there is none); each new
 * value flips `data-pop` between 'a' and 'b', so the CSS animation restarts every time. Nothing is marked on the first
 * render (the server's HTML, hydration, a page opened again), and while `appPopHold` is true (the field's picker is
 * open) a change waits until it closes. Reads the value only: it changes nothing in the form.
 */
@Directive({ selector: '[appPop]', host: { '[attr.data-pop]': 'pop()' } })
export class Pop {
  readonly appPop = input<unknown>(null);
  readonly appPopHold = input(false);

  private first = true;
  private applied: unknown = null;
  private turns = 0;
  private shown: 'a' | 'b' | null = null;

  protected readonly pop = computed(() => {
    const value = this.appPop();
    const hold = this.appPopHold();
    if (this.first) {
      this.first = false;
      this.applied = value;
      return null;
    }
    if (hold || Object.is(value, this.applied)) {
      return this.shown;
    }
    this.applied = value;
    this.turns += 1;
    this.shown =
      value === null || value === undefined || value === '' ? null : this.turns % 2 ? 'a' : 'b';
    return this.shown;
  });
}

/**
 * Presentation only: the search card's shake. Each search attempt flips the form's `data-shake` between 'a' and 'b', so
 * the fields the search could not use shake once per attempt (styles.css); any click or typing clears it, so a field
 * that turns invalid while the person edits never shakes.
 */
export class ShakeTurn {
  private readonly turn = signal(0);
  private readonly on = signal(false);

  readonly attr = computed(() => (this.on() ? (this.turn() % 2 ? 'a' : 'b') : null));

  attempt(): void {
    this.turn.update((turn) => turn + 1);
    this.on.set(true);
  }

  clear(): void {
    this.on.set(false);
  }
}
