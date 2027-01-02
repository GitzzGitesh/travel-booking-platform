import type { DestroyRef } from '@angular/core';
import { loadLenis, motionProfile } from './motion';

/**
 * Lenis smooth wheel scrolling for the whole app (ADR 0055; call inside afterNextRender). Only with a mouse or trackpad
 * on a wide window: touch keeps its native scrolling, and reduced motion or Save-Data keeps the browser's. The page
 * still scrolls natively (Lenis moves the real scroll position), so the sticky header, ScrollTrigger, focus and links
 * to a part of the page work as before.
 */
export function smoothScroll(destroyRef: DestroyRef): void {
  const { reduced, lite } = motionProfile();
  if (reduced || lite) {
    return;
  }
  let destroyed = false;
  let stop: (() => void) | undefined;
  destroyRef.onDestroy(() => {
    destroyed = true;
    stop?.();
  });
  void loadLenis().then((Lenis) => {
    if (!Lenis || destroyed) {
      return;
    }
    const lenis = new Lenis({
      autoRaf: true,
      lerp: 0.12,
      // Lists and panels that scroll on their own keep doing so, and an open dialog holds the page still behind it.
      allowNestedScroll: true,
      prevent: (node) => node.closest('dialog, [popover], [role="listbox"]') !== null,
    });
    // A press, a key or Back may move the page itself (another page, a field, the results): a glide still under way ends
    // there, or it would pull the page back to where the wheel was heading.
    // Stopped where it is, never scrolled there: Lenis learns a longer page a moment late, and would move the page to its
    // old length, away from under the press.
    const settle = (): void => lenis.reset();
    const moves = ['pointerdown', 'keydown', 'popstate'] as const;
    moves.forEach((move) => addEventListener(move, settle, { capture: true, passive: true }));
    stop = () => {
      moves.forEach((move) => removeEventListener(move, settle, { capture: true }));
      lenis.destroy();
    };
  });
}
