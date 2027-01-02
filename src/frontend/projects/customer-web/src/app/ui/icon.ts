import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

/** Each icon as the shape its soft orange tint fills, and the lines drawn over it (Lucide's 24px grid). */
const shapes = {
  plane: [
    'M17.8 19.2 16 11l3.5-3.5C21 6 21.5 4 21 3c-1-.5-3 0-4.5 1.5L13 8 4.8 6.2c-.5-.1-.9.1-1.1.5l-.3.5c-.2.5-.1 1 .3 1.3L9 12l-2 3H4l-1 1 3 2 2 3 1-1v-3l3-2 3.5 5.3c.3.4.8.5 1.3.3l.5-.2c.4-.3.6-.7.5-1.2z',
    '',
  ],
  takeoff: [
    'M6.4 17.4 4 17l-2-4 1.1-.6a2 2 0 0 1 1.8 0l.2.1a2 2 0 0 0 1.8 0l3.1-1.6-5-5 1.3-.6a2 2 0 0 1 1.6 0L15 8.5l4-2a2.5 2.5 0 0 1 3 .6 1 1 0 0 1-.4 1.6L8 17.1a2.5 2.5 0 0 1-1.6.3z',
    'M2 22h20',
  ],
  landing: [
    'M3.8 10.8 2 9l.5-4.5 1.1.5a2 2 0 0 1 1 1.4 2 2 0 0 0 1.4 1.4L9 8.6l-.5-7 1.3.4A2 2 0 0 1 11 3.3l3.4 6.8 4.3 1.1a2.5 2.5 0 0 1 1.9 2.3 1 1 0 0 1-1.3 1L5.5 11.7a2.5 2.5 0 0 1-1.7-.9z',
    'M2 22h20',
  ],
  suitcase: [
    'M6 7h12a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2z',
    'M9 7V5a2 2 0 0 1 2-2h2a2 2 0 0 1 2 2v2M9 11v5M15 11v5',
  ],
  ticket: [
    'M3 9a3 3 0 0 1 0 6v2a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-2a3 3 0 0 1 0-6V7a2 2 0 0 0-2-2H5a2 2 0 0 0-2 2z',
    'M14 5v2M14 17v2M14 11v2',
  ],
  passport: [
    'M6 2h12a2 2 0 0 1 2 2v16a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2z',
    'M12 13.5a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7zM8.5 10h7M8 17.5h8',
  ],
  calendar: [
    'M5 4h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2z',
    'M8 2v4M16 2v4M3 10h18',
  ],
  user: ['M12 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8z', 'M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2'],
  users: [
    'M9 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8z',
    'M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2M22 21v-2a4 4 0 0 0-3-3.9M16 3.1a4 4 0 0 1 0 7.8',
  ],
  bed: ['M2 8h18a2 2 0 0 1 2 2v7H2z', 'M2 4v16M22 17v3M6 8v9'],
  clock: ['M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18z', 'M12 7v5l3 2'],
  pin: [
    'M20 10c0 5-5.5 10.2-7.4 11.8a1 1 0 0 1-1.2 0C9.5 20.2 4 15 4 10a8 8 0 0 1 16 0z',
    'M12 13a3 3 0 1 0 0-6 3 3 0 0 0 0 6z',
  ],
  wallet: [
    'M5 7h14a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 0 2 2z',
    'M3 5a2 2 0 0 1 2-2h12v4M17 13.5h.01',
  ],
  bell: [
    'M3.3 15.3A1 1 0 0 0 4 17h16a1 1 0 0 0 .7-1.7C19.4 14 18 12.5 18 8A6 6 0 0 0 6 8c0 4.5-1.4 6-2.7 7.3z',
    'M10.3 21a2 2 0 0 0 3.4 0',
  ],
  download: ['M3 15h18v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z', 'M7 10l5 5 5-5M12 15V3'],
  phone: [
    'M22 16.9v3a2 2 0 0 1-2.2 2A19.8 19.8 0 0 1 2.1 4.2 2 2 0 0 1 4.1 2h3a2 2 0 0 1 2 1.7c.1 1 .4 1.9.7 2.8a2 2 0 0 1-.5 2.1L8.1 9.9a16 16 0 0 0 6 6l1.3-1.3a2 2 0 0 1 2.1-.4c.9.3 1.8.6 2.8.7a2 2 0 0 1 1.7 2z',
    '',
  ],
  mail: [
    'M4 4h16a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2z',
    'm22 7-10 6L2 7',
  ],
  shield: ['M20 13c0 5-3.5 7.5-8 9-4.5-1.5-8-4-8-9V6l8-3 8 3z', 'm9 12 2 2 4-4'],
  check: ['M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18z', 'm8.5 12 2.5 2.5 4.5-5'],
  cancel: ['M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18z', 'm15 9-6 6M9 9l6 6'],
  info: ['M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18z', 'M12 16v-5M12 8h.01'],
  document: [
    'M6 2h9l5 5v13a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2z',
    'M14 2v6h6M8 13h8M8 17h5',
  ],
  receipt: [
    'M4 2v20l3-2 2.5 2 2.5-2 2.5 2 2.5-2 3 2V2l-3 2-2.5-2L12 4 9.5 2 7 4z',
    'M8 9h8M8 13h6',
  ],
  seat: ['M7 4a2 2 0 0 1 4 0l1 8h5a2 2 0 0 1 2 2v3H9.5a2 2 0 0 1-2-1.7z', 'M9 21h9M13 9h5'],
  meal: ['M4 15a8 8 0 0 1 16 0z', 'M2 15h20M5 19h14M12 7V5'],
  globe: [
    'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18z',
    'M3 12h18M12 3c2.5 2.6 3.8 5.6 3.8 9S14.5 18.4 12 21c-2.5-2.6-3.8-5.6-3.8-9S9.5 5.6 12 3z',
  ],
  battery: [
    'M4 7h13a2 2 0 0 1 2 2v6a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2z',
    'M22 11v2M11 9l-2 3h3l-2 3',
  ],
  heart: [
    'M12 20.5S3.5 15.6 3.5 9.3A4.8 4.8 0 0 1 12 6.4a4.8 4.8 0 0 1 8.5 2.9c0 6.3-8.5 11.2-8.5 11.2z',
    '',
  ],
  chart: ['M4 20V9l5 4 4-6 7 5v8z', 'M4 9l5 4 4-6 7 5M4 20h16'],
  logout: ['M9 3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h4z', 'M16 17l5-5-5-5M21 12H9'],
} as const;

export type IconName = keyof typeof shapes;

/** A decorative duotone travel icon: 1.75px lines in the text's colour over a soft orange tint (production.css, .duo). */
@Component({
  selector: 'app-icon',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <svg class="duo" viewBox="0 0 24 24" aria-hidden="true" focusable="false">
      <path class="tint" [attr.d]="shape()[0]" />
      @if (shape()[1]) {
        <path [attr.d]="shape()[1]" />
      }
    </svg>
  `,
})
export class Icon {
  readonly name = input.required<IconName>();
  protected readonly shape = computed(() => shapes[this.name()]);
}
