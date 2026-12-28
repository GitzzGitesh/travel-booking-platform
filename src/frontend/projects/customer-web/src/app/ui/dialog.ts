/**
 * Native modal <dialog> helpers: the browser provides the focus trap, Escape to close, and an inert page behind.
 * On wide screens a dialog opened from an anchor is placed next to it like a popover; on phones the
 * `dialog.modal-sheet` styles turn every dialog into a bottom sheet. Browser-only: call from event handlers.
 */
const wideScreen = '(min-width: 640px)';
const margin = 16;
const gap = 8;

export function openSheet(dialog: HTMLDialogElement, anchor?: HTMLElement | null): void {
  if (dialog.open) {
    return;
  }
  dialog.removeAttribute('aria-hidden');
  dialog.inert = false;
  dialog.showModal();
  hideFromAssistiveTechOnClose(dialog);
  const anchored = !!anchor && window.matchMedia(wideScreen).matches;
  dialog.classList.toggle('anchored', anchored);
  delete dialog.dataset['side'];
  if (!anchored) {
    dialog.style.removeProperty('top');
    dialog.style.removeProperty('left');
    return;
  }

  const target = anchor.getBoundingClientRect();
  const width = dialog.offsetWidth;
  const height = dialog.offsetHeight;
  const rtl = getComputedStyle(anchor).direction === 'rtl';

  let top = target.bottom + gap;
  if (top + height > window.innerHeight - margin) {
    const above = target.top - gap - height;
    top = above >= margin ? above : Math.max(margin, window.innerHeight - margin - height);
  }
  // Presentation only: a popover above its field grows up from it (styles.css, dialog.modal-sheet[data-side]).
  if (top < target.top) {
    dialog.dataset['side'] = 'above';
  }
  const preferred = rtl ? target.right - width : target.left;
  const left = Math.min(Math.max(margin, preferred), window.innerWidth - margin - width);

  dialog.style.top = `${Math.round(top)}px`;
  dialog.style.left = `${Math.round(Math.max(margin, left))}px`;
}

/**
 * A closing dialog stays rendered while its exit transition runs (styles.css, display allow-discrete), so its content
 * would still be in the accessibility tree, and reachable by role, after it closed. The moment `open` goes, whatever
 * closed it (Escape, a button, light dismiss), the dialog is hidden from assistive technology and made inert; openSheet undoes both.
 */
function hideFromAssistiveTechOnClose(dialog: HTMLDialogElement): void {
  if (typeof MutationObserver !== 'function') {
    return;
  }
  const observer = new MutationObserver(() => {
    if (!dialog.open) {
      dialog.setAttribute('aria-hidden', 'true');
      dialog.inert = true;
      observer.disconnect();
    }
  });
  observer.observe(dialog, { attributes: true, attributeFilter: ['open'] });
}

/** Light dismiss: a click on the backdrop targets the dialog element itself, never its content. */
export function closeOnBackdropClick(event: MouseEvent): void {
  const dialog = event.currentTarget as HTMLDialogElement;
  if (event.target === dialog) {
    dialog.close();
  }
}
