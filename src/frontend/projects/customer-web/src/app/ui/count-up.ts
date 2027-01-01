import { afterNextRender, DestroyRef, Directive, ElementRef, inject } from '@angular/core';
import { motionProfile } from './motion';

const duration = 700;

/** The digits of `text` counted to `share` of their value, in the text's own format ("€312.40" → "€31.24"). */
export function countedText(text: string, share: number): string {
  return text.replace(/\d[\d.,\s]*/, (amount) => {
    const decimals = /[.,](\d+)\s*$/.exec(amount)?.[1].length ?? 0;
    let left = String(Math.round(Number(amount.replace(/\D/g, '')) * share)).padStart(
      decimals + 1,
      '0',
    );
    let counted = '';
    for (const char of [...amount].reverse()) {
      if (/\d/.test(char)) {
        counted = left.slice(-1) + counted;
        left = left.slice(0, -1);
      } else if (left) {
        counted = char + counted;
      }
    }
    return counted;
  });
}

/**
 * Presentation only: a price counts up to its value once, when it first shows. It writes to the element's own text and
 * always ends on exactly the text Angular put there; if that changes meanwhile (a new price), it stops at once.
 */
@Directive({ selector: '[appCountUp]' })
export class CountUp {
  constructor() {
    const element = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    const destroyRef = inject(DestroyRef);
    afterNextRender(() => {
      const node = [...element.childNodes].find((child) => /\d/.test(child.nodeValue ?? ''));
      if (!node || motionProfile().reduced) {
        return;
      }
      const text = node.nodeValue!;
      let shown = text;
      let began = 0;
      let frame = 0;
      const step = (now: number): void => {
        if (node.nodeValue !== shown) {
          return; // the price itself changed: it stays as written
        }
        began ||= now;
        const time = Math.min(1, (now - began) / duration);
        shown = time < 1 ? countedText(text, 1 - (1 - time) ** 4) : text;
        node.nodeValue = shown;
        if (time < 1) {
          frame = requestAnimationFrame(step);
        }
      };
      frame = requestAnimationFrame(step);
      destroyRef.onDestroy(() => cancelAnimationFrame(frame));
    });
  }
}
