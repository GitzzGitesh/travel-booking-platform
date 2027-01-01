import type { DestroyRef } from '@angular/core';

/**
 * Presentation only: a soft circle opens from the point pressed on any button (.btn) and fades (styles.css,
 * .press-ripple). One listener for the whole app; the search button draws its own (ui/search-button.ts).
 */
export function rippleOnPress(destroyRef: DestroyRef): void {
  const press = (event: PointerEvent): void => {
    const button = (event.target as Element | null)?.closest?.('.btn:not([appSearchButton])');
    if (!button || button.matches(':disabled, [aria-disabled="true"]')) {
      return;
    }
    const box = button.getBoundingClientRect();
    const ripple = document.createElement('span');
    ripple.className = 'press-ripple';
    ripple.setAttribute('aria-hidden', 'true');
    ripple.style.left = `${event.clientX - box.left}px`;
    ripple.style.top = `${event.clientY - box.top}px`;
    ripple.addEventListener('animationend', () => ripple.remove());
    button.querySelector('.press-ripple')?.remove();
    button.append(ripple);
  };
  document.addEventListener('pointerdown', press, { passive: true });
  destroyRef.onDestroy(() => document.removeEventListener('pointerdown', press));
}
