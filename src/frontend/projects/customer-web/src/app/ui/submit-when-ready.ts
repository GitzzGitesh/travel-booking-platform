import { Directive, ElementRef, afterNextRender, inject, signal } from '@angular/core';

/**
 * The submit button of a form in server-rendered HTML. Until the page is interactive the browser would submit the form
 * itself: the page reloads and what was typed is lost. So the server renders a plain button, which becomes the submit
 * button once the page is interactive, and a click made before that (Angular replays it after hydration) submits then.
 */
@Directive({
  selector: 'button[appSubmitWhenReady]',
  host: { '[attr.type]': "ready() ? 'submit' : 'button'", '(click)': 'clicked($event)' },
})
export class SubmitWhenReady {
  private readonly button = inject<ElementRef<HTMLButtonElement>>(ElementRef).nativeElement;
  private readyAt = Infinity;
  protected readonly ready = signal(false);

  constructor() {
    afterNextRender(() => {
      this.readyAt = performance.now();
      this.ready.set(true);
    });
  }

  // Both times are on the page's own clock. A later click submits by itself, as any submit button does.
  protected clicked(event: Event): void {
    if (event.timeStamp < this.readyAt) {
      this.button.form?.requestSubmit();
    }
  }
}
