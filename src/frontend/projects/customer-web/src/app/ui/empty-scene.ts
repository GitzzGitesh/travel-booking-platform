import { ChangeDetectionStrategy, Component } from '@angular/core';

/** Decorative: a plane arriving over soft clouds, above an empty list or a sign-in prompt (styles.css, .empty-state). */
@Component({
  selector: 'app-empty-scene',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { 'aria-hidden': 'true' },
  template: `
    <svg class="scene" viewBox="0 0 240 120">
      <path
        d="M18 104C60 104 84 88 112 62"
        fill="none"
        stroke="var(--color-brand-line)"
        stroke-width="3"
        stroke-linecap="round"
        stroke-dasharray="0 9"
      />
      <g fill="var(--color-fill)">
        <path
          d="M150 104h62a14 14 0 0 0 2-27.8 20 20 0 0 0-37-7.2 17 17 0 0 0-25 11.500A12 12 0 0 0 150 104z"
        />
        <path
          d="M34 56h36a9 9 0 0 0 1-17.9 13 13 0 0 0-24-4.600A11 11 0 0 0 34 41a7.5 7.5 0 0 0 0 15z"
        />
      </g>
      <g class="scene-plane">
        <path
          transform="translate(112 8) scale(2.3)"
          fill="var(--color-brand-soft)"
          stroke="var(--color-accent-text)"
          stroke-width="1.4"
          stroke-linejoin="round"
          d="M17.8 19.2 16 11l3.5-3.5C21 6 21.5 4 21 3c-1-.5-3 0-4.5 1.5L13 8 4.8 6.2c-.5-.1-.9.1-1.1.5l-.3.5c-.2.5-.1 1 .3 1.3L9 12l-2 3H4l-1 1 3 2 2 3 1-1v-3l3-2 3.5 5.3c.3.4.8.5 1.3.3l.5-.2c.4-.3.6-.7.5-1.2z"
        />
      </g>
    </svg>
  `,
})
export class EmptyScene {}
