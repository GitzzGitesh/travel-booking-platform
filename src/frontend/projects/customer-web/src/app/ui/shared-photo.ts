import { DOCUMENT } from '@angular/common';
import { inject, Injectable } from '@angular/core';
import {
  NavigationCancel,
  NavigationEnd,
  NavigationError,
  NavigationSkipped,
  Router,
} from '@angular/router';

/** The view-transition name the clicked card's photo frame and the search hero's photograph share (styles.css). */
export const sharedPhotoName = 'dest-photo';

/**
 * Presentation only: a home card whose link opens a search page (a destination's flight search, an offer's search)
 * hands its photo frame to the coming navigation, so the photo grows into the search hero's photograph (a view
 * transition, app.config.ts). The link, its route and its query are unchanged, and nothing else depends on this. Only
 * where the browser has the View Transitions API and motion is not reduced; a modified click (a new tab) or another
 * button marks nothing. Whatever happens to the navigation, the mark is cleared when it ends.
 */
@Injectable({ providedIn: 'root' })
export class SharedPhoto {
  private readonly document = inject(DOCUMENT);
  private pending: HTMLElement | null = null;

  constructor() {
    inject(Router).events.subscribe((event) => {
      if (
        event instanceof NavigationEnd ||
        event instanceof NavigationCancel ||
        event instanceof NavigationError ||
        event instanceof NavigationSkipped
      ) {
        this.clear();
      }
    });
  }

  /** On a card link's click: names the photo frame (`selector`, inside the card's list item) for the transition. */
  mark(event: MouseEvent, selector: string): void {
    this.clear();
    const view = this.document.defaultView;
    if (
      event.button !== 0 ||
      event.metaKey ||
      event.ctrlKey ||
      event.shiftKey ||
      event.altKey ||
      typeof this.document.startViewTransition !== 'function' ||
      !view ||
      typeof view.matchMedia !== 'function' ||
      view.matchMedia('(prefers-reduced-motion: reduce)').matches
    ) {
      return;
    }
    const frame = (event.currentTarget as Element | null)
      ?.closest('li')
      ?.querySelector<HTMLElement>(selector);
    if (frame) {
      frame.style.viewTransitionName = sharedPhotoName;
      this.pending = frame;
    }
  }

  /** The marked frame for the navigation whose view transition starts now (once). */
  take(): HTMLElement | null {
    const frame = this.pending;
    this.pending = null;
    return frame;
  }

  private clear(): void {
    this.pending?.style.removeProperty('view-transition-name');
    this.pending = null;
  }
}
