import type { DestroyRef } from '@angular/core';
import type { gsap as GsapCore } from 'gsap';
import type { ScrollTrigger as ScrollTriggerPlugin } from 'gsap/ScrollTrigger';
import type Lenis from 'lenis';

/**
 * The only module that loads the motion libraries (ADR 0041, 0055): GSAP with ScrollTrigger, and Lenis, arrive through
 * dynamic import() in the browser, after hydration: call these only inside afterNextRender. They are lazy chunks, never in the initial bundle or the server
 * render. Every motion is decorative: a failed GSAP import resolves to null, marks <html data-motion="off"> and the
 * page stays as the server rendered it.
 */
export interface Motion {
  readonly gsap: typeof GsapCore;
  readonly ScrollTrigger: typeof ScrollTriggerPlugin;
}

/** How much motion this visitor gets (design-system.md, Motion): none when reduced; a lighter set when lite. */
export interface MotionProfile {
  /**
   * prefers-reduced-motion: no movement at all, and content shows at once. Also where matchMedia is missing or cannot
   * report changes (no addEventListener, as in Safari before 14), which GSAP's matchMedia and ScrollTrigger need.
   */
  readonly reduced: boolean;
  /** Phones, tablets and coarse pointers, or Save-Data: no parallax or clip reveal, shorter durations and stagger. */
  readonly lite: boolean;
  /** Save-Data: also no intro. */
  readonly saveData: boolean;
}

/** customer-web's --ease-smooth, cubic-bezier(0.22, 1, 0.36, 1), is easeOutQuint: GSAP's power4.out (no CustomEase). */
export const easeSmooth = 'power4.out';

let gsapLoad: Promise<Motion | null> | undefined;

function motionOff(): void {
  document.documentElement.dataset['motion'] = 'off';
}

/** GSAP and ScrollTrigger, loaded once and registered once. */
export function loadGsap(): Promise<Motion | null> {
  return (gsapLoad ??= Promise.all([import('gsap'), import('gsap/ScrollTrigger')]).then(
    ([core, scroll]) => {
      core.gsap.registerPlugin(scroll.ScrollTrigger);
      return { gsap: core.gsap, ScrollTrigger: scroll.ScrollTrigger };
    },
    () => {
      gsapLoad = undefined; // a later page may try again
      motionOff();
      return null;
    },
  ));
}

/** Lenis (smooth wheel scrolling, ADR 0055), loaded the same way; null if it cannot load: scrolling stays native. */
export function loadLenis(): Promise<typeof Lenis | null> {
  return import('lenis').then(
    (module) => module.default,
    () => null,
  );
}

export function motionProfile(): MotionProfile {
  if (
    typeof matchMedia !== 'function' ||
    typeof matchMedia('(min-width: 0px)').addEventListener !== 'function'
  ) {
    return { reduced: true, lite: true, saveData: false };
  }
  const saveData =
    (navigator as Navigator & { connection?: { saveData?: boolean } }).connection?.saveData ===
    true;
  return {
    reduced: matchMedia('(prefers-reduced-motion: reduce)').matches,
    lite: saveData || matchMedia('(max-width: 767.98px), (pointer: coarse)').matches,
    saveData,
  };
}

/**
 * Builds one component's motion once GSAP has loaded (call inside afterNextRender): nothing under reduced motion, or if
 * the component was destroyed while GSAP loaded, or if it failed to load. Everything `build` creates (tweens, timelines,
 * ScrollTriggers, gsap.matchMedia) lives in a gsap.context scoped to `scope`, reverted when the component is destroyed:
 * its tweens and triggers are killed and its inline styles removed, so nothing leaks across routes.
 *
 * `afterScroll`: build only once the router has restored the scroll position (Back, Forward), so whatever `build`
 * measures with belowTheFold is measured where the page will actually be. The router restores it after a timeout or
 * the next frame, whichever comes first; waiting for a frame and then a timeout comes after both.
 */
export function runMotion(
  scope: Element,
  destroyRef: DestroyRef,
  build: (motion: Motion, profile: MotionProfile) => void | (() => void),
  options: { readonly afterScroll?: boolean } = {},
): void {
  const profile = motionProfile();
  if (profile.reduced) {
    return;
  }
  let destroyed = false;
  let revert: (() => void) | undefined;
  destroyRef.onDestroy(() => {
    destroyed = true;
    revert?.();
  });
  const settled = options.afterScroll
    ? new Promise<void>((resolve) => requestAnimationFrame(() => setTimeout(resolve)))
    : Promise.resolve();
  void Promise.all([loadGsap(), settled]).then(([motion]) => {
    if (!motion || destroyed) {
      return;
    }
    const context = motion.gsap.context(() => build(motion, profile), scope);
    revert = () => context.revert();
  });
}

let refreshQueued = false;

/** Recomputes every ScrollTrigger's positions once, on the next frame (after cards are added or removed). */
export function refreshScrollTriggers(): void {
  if (refreshQueued || !gsapLoad) {
    return;
  }
  refreshQueued = true;
  requestAnimationFrame(() => {
    refreshQueued = false;
    void gsapLoad?.then((motion) => motion?.ScrollTrigger.refresh());
  });
}

/** Whether the element starts below the window: only those may wait hidden for a scroll reveal. */
export function belowTheFold(element: Element): boolean {
  return element.getBoundingClientRect().top > innerHeight;
}
