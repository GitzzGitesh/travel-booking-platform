import { ChangeDetectionStrategy, Component } from '@angular/core';

/** Decorative: a packed suitcase with a plane setting off over it, above an empty list or a sign-in prompt (styles.css). */
@Component({
  selector: 'app-empty-scene',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { 'aria-hidden': 'true' },
  template: `
    <svg class="scene" viewBox="0 0 240 136">
      <ellipse cx="116" cy="127" rx="82" ry="6" fill="var(--color-fill)" />
      <g fill="var(--color-fill)">
        <path
          d="M34 66h34a9 9 0 0 0 1-17.9 13 13 0 0 0-24-4.6A11 11 0 0 0 34 51a7.5 7.5 0 0 0 0 15z"
        />
        <path d="M184 96h30a8 8 0 0 0 1-15.9 11 11 0 0 0-20.5-4A10 10 0 0 0 184 96z" />
      </g>
      <g stroke="var(--color-accent-text)" stroke-width="2.5" stroke-linejoin="round">
        <path d="M98 58V46a6 6 0 0 1 6-6h24a6 6 0 0 1 6 6v12" fill="none" />
        <rect x="70" y="58" width="92" height="64" rx="10" fill="var(--color-brand-soft)" />
        <path d="M88 58v64M144 58v64" stroke="var(--color-brand-line)" />
        <path d="M84 122v5M148 122v5" stroke-linecap="round" />
      </g>
      <circle cx="116" cy="88" r="13" fill="var(--color-brand)" />
      <path
        d="M116 95.5s-6.5-4-6.5-8.3a3.6 3.6 0 0 1 6.5-2.1 3.6 3.6 0 0 1 6.5 2.1c0 4.3-6.5 8.3-6.5 8.3z"
        fill="#fff"
      />
      <path
        d="M150 44C166 42 176 36 186 26"
        fill="none"
        stroke="var(--color-brand-line)"
        stroke-width="3"
        stroke-linecap="round"
        stroke-dasharray="0 8"
      />
      <g class="scene-plane">
        <path
          transform="translate(184 2) scale(1.5)"
          fill="var(--color-brand-soft)"
          stroke="var(--color-accent-text)"
          stroke-width="1.6"
          stroke-linejoin="round"
          d="M17.8 19.2 16 11l3.5-3.5C21 6 21.5 4 21 3c-1-.5-3 0-4.5 1.5L13 8 4.8 6.2c-.5-.1-.9.1-1.1.5l-.3.5c-.2.5-.1 1 .3 1.3L9 12l-2 3H4l-1 1 3 2 2 3 1-1v-3l3-2 3.5 5.3c.3.4.8.5 1.3.3l.5-.2c.4-.3.6-.7.5-1.2z"
        />
      </g>
    </svg>
  `,
})
export class EmptyScene {}
