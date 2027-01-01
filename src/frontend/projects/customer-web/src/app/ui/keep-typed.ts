import { Directive, ElementRef, afterNextRender, inject } from '@angular/core';

/**
 * Keeps what was typed into a server-rendered text field before the page was interactive: its form starts empty and
 * would clear the field. The text is put back once the page is interactive, as if it was typed then. A value the server
 * rendered itself is not typed text (it is the field's default value).
 */
@Directive({ selector: 'input[appKeepTyped]' })
export class KeepTyped {
  constructor() {
    const field = inject<ElementRef<HTMLInputElement>>(ElementRef).nativeElement;
    const typed = field.value !== field.defaultValue ? field.value : ''; // read before the form writes to the field
    afterNextRender(() => {
      if (typed && field.value !== typed) {
        field.value = typed;
        field.dispatchEvent(new Event('input', { bubbles: true }));
      }
    });
  }
}
