import { ChangeDetectionStrategy, Component, input, signal } from '@angular/core';

/** Copies a short text (a booking reference) and says so in a toast; where the clipboard is refused, it says that too. */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  selector: 'app-copy-button',
  template: `
    <button type="button" class="icon-btn" [attr.aria-label]="'Copy ' + what()" (click)="copy()">
      <svg class="icon" viewBox="0 0 24 24" aria-hidden="true">
        @if (result() === 'copied') {
          <path class="tick" d="M20 6 9 17l-5-5" />
        } @else {
          <rect x="8" y="8" width="14" height="14" rx="2" />
          <path d="M4 16a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2" />
        }
      </svg>
    </button>
    <span class="visually-hidden" role="status">{{ text() }}</span>
    @if (result()) {
      <span class="toast passing" aria-hidden="true">
        @if (result() === 'copied') {
          <svg class="draw-check" viewBox="0 0 24 24">
            <path d="m7 12.5 3.5 3.5L17 9" pathLength="1" />
          </svg>
        }
        {{ text() }}
      </span>
    }
  `,
  styles: `
    .tick {
      color: var(--color-success);
      animation: tick-in var(--duration-spring) var(--ease-spring);
      transform-origin: center;
    }
    @keyframes tick-in {
      from {
        opacity: 0;
        transform: scale(0.4);
      }
    }
  `,
})
export class CopyButton {
  readonly value = input.required<string>();
  /** What is copied, in words: "booking reference". */
  readonly what = input.required<string>();

  protected readonly result = signal<'copied' | 'refused' | null>(null);

  protected text(): string {
    const what = this.what();
    switch (this.result()) {
      case 'copied':
        return `${what.charAt(0).toUpperCase()}${what.slice(1)} copied`;
      case 'refused':
        return `Your browser did not let us copy the ${what}`;
      default:
        return '';
    }
  }

  protected async copy(): Promise<void> {
    this.result.set(null);
    try {
      await navigator.clipboard.writeText(this.value());
      this.result.set('copied');
    } catch {
      this.result.set('refused');
    }
  }
}
