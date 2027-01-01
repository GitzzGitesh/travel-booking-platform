/**
 * FLIP: items that stay in a list glide from where they were to where the change puts them. Call the returned
 * function once the new order is rendered. Transform only; nothing moves under reduced motion or without the Web
 * Animations API.
 */
export function recordPositions(list: HTMLElement): () => void {
  const before = new Map(
    [...list.children].map((item) => [item, item.getBoundingClientRect().top] as const),
  );
  return () => {
    if (matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    for (const item of list.children) {
      const from = before.get(item);
      const shift = from === undefined ? 0 : from - item.getBoundingClientRect().top;
      if (shift && typeof item.animate === 'function') {
        item.animate([{ transform: `translateY(${shift}px)` }, { transform: 'none' }], {
          duration: 420,
          easing: 'cubic-bezier(0.22, 1, 0.36, 1)',
        });
      }
    }
  };
}
