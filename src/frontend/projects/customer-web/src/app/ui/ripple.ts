import { Directive, ElementRef, inject } from '@angular/core';

/** Presentation only: a soft white circle opens from the point pressed and fades (styles.css, .press-ripple). */
@Directive({ selector: 'button[appRipple]', host: { '(pointerdown)': 'press($event)' } })
export class Ripple {
  private readonly button = inject<ElementRef<HTMLButtonElement>>(ElementRef).nativeElement;

  protected press(event: PointerEvent): void {
    const box = this.button.getBoundingClientRect();
    const ripple = document.createElement('span');
    ripple.className = 'press-ripple';
    ripple.setAttribute('aria-hidden', 'true');
    ripple.style.left = `${event.clientX - box.left}px`;
    ripple.style.top = `${event.clientY - box.top}px`;
    ripple.addEventListener('animationend', () => ripple.remove());
    this.button.querySelector('.press-ripple')?.remove();
    this.button.append(ripple);
  }
}
