import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';

export interface Crumb {
  readonly label: string;
  readonly path: string;
}

/** Where there is land, row by row from north to south: first and last column of each run, one dot per 6 degrees. */
const land = [
  [12, 16, 20, 26, 46, 50],
  [3, 7, 9, 16, 21, 25, 33, 35, 38, 56],
  [3, 15, 22, 23, 32, 57],
  [8, 15, 17, 19, 29, 29, 31, 55],
  [9, 19, 30, 53],
  [10, 18, 29, 32, 34, 50, 53, 53],
  [11, 17, 29, 34, 36, 49, 53, 53],
  [12, 13, 16, 16, 27, 38, 41, 48],
  [13, 14, 16, 17, 27, 38, 42, 43, 46, 48],
  [15, 16, 27, 37, 42, 43, 47, 47, 50, 50],
  [17, 20, 29, 37, 43, 43, 49, 50],
  [17, 22, 31, 36, 46, 49],
  [17, 24, 32, 36, 47, 49, 53, 53],
  [18, 24, 32, 35, 37, 37, 51, 52],
  [19, 23, 32, 35, 37, 37, 49, 54],
  [19, 22, 33, 35, 49, 55],
  [18, 20, 33, 33, 53, 54, 58, 58],
  [18, 19, 58, 58],
];

/** The land as one path of round dots (zero-length lines with round caps). */
const map = land
  .map((runs, row) => {
    let dots = '';
    for (let i = 0; i < runs.length; i += 2) {
      for (let column = runs[i]; column <= runs[i + 1]; column++) {
        dots += `M${column * 8 + 4} ${row * 8 + 4}h0`;
      }
    }
    return dots;
  })
  .join('');

/** The skyline: blocks, domes, a minaret and a lighthouse, standing on one line; then the palms' stems and leaves. */
const skyline =
  'M0 70V58h26V46h34v12h14V40a17 17 0 0 1 34 0v18h12V22l3-3V9l5-7 5 7v10l3 3v36h16V48h30v10h10V36a22 22 0 0 1 44 0v22h12V44h28v14h40V50h26v8h8l4-36h-2v-4h3v-6l5-5 5 5v6h3v4h-2l4 36h40v12z';
const stems =
  'M268 58c-1-12 0-20 3-28m0 0c-7-4-13-2-16 3m16-3c-3-7-9-9-14-7m14 7c2-7 8-10 13-8m-13 8c7-3 13-1 15 4m93 24c0-9 1-15 3-21m0 0c-6-3-10-1-12 2m12-2c-2-6-7-7-11-5m11 5c2-5 6-7 10-6m-10 6c5-2 10-1 12 3';

/**
 * The head of every page but home and the searches: where it is (breadcrumb), its title, and room for more, on a soft
 * orange band with a faint world map, or over a photograph. It spans the window, so it sits before the page's column.
 */
@Component({
  selector: 'app-page-band',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <div class="band" [class.photo]="photo()">
      @if (photo(); as src) {
        <img class="backdrop" [src]="src" alt="" />
      } @else {
        <svg class="map" viewBox="0 0 480 148" aria-hidden="true" focusable="false">
          <path class="dots" [attr.d]="map" />
          <path class="way" d="M262 46C300 8 352 10 398 40" />
          <path
            class="plane"
            transform="translate(392 30) rotate(78 12 12)"
            d="M17.8 19.2 16 11l3.5-3.5C21 6 21.5 4 21 3c-1-.5-3 0-4.5 1.5L13 8 4.8 6.2c-.5-.1-.9.1-1.1.5l-.3.5c-.2.5-.1 1 .3 1.3L9 12l-2 3H4l-1 1 3 2 2 3 1-1v-3l3-2 3.5 5.3c.3.4.8.5 1.3.3l.5-.2c.4-.3.6-.7.5-1.2z"
          />
        </svg>
      }
      <!-- A skyline at the foot of the band: domes, a minaret, palms and arches. -->
      @if (!photo()) {
        <svg class="skyline" viewBox="0 0 420 70" aria-hidden="true" focusable="false">
          <path [attr.d]="skyline" />
          <path class="stem" [attr.d]="stems" />
        </svg>
      }
      <div class="page inner">
        <nav class="crumbs no-print" aria-label="Breadcrumb">
          <ol>
            <li><a routerLink="/">Home</a></li>
            @for (crumb of crumbs(); track crumb.path) {
              <li>
                <a [routerLink]="crumb.path">{{ crumb.label }}</a>
              </li>
            }
            <li aria-current="page">{{ here() || heading() }}</li>
          </ol>
        </nav>
        <div class="title">
          <h1>{{ heading() }}</h1>
          <ng-content select="[bandAction]" />
        </div>
        <ng-content />
      </div>
    </div>
  `,
  styles: `
    .band {
      position: relative;
      isolation: isolate;
      overflow: hidden;
      border-block-end: 1px solid var(--color-hairline);
      background: linear-gradient(100deg, #ffe3cf 0%, #ffeedf 50%, #ffe6d3 100%);
    }
    .inner {
      display: grid;
      gap: var(--space-2);
      padding-block: var(--space-4) calc(var(--space-5) + 24px);
    }
    /* The cards below rise 24px over the band (production.css); the skyline stands on their upper edge. */
    .skyline {
      position: absolute;
      inset-block-end: 20px;
      inset-inline-end: max(var(--gutter), calc((100% - var(--page-max)) / 2));
      z-index: -1;
      width: 420px;
      fill: var(--color-brand);
      opacity: 0.2;
    }
    .stem {
      fill: none;
      stroke: var(--color-brand);
      stroke-width: 2.5;
      stroke-linecap: round;
    }
    .map {
      position: absolute;
      inset-block: 50% auto;
      inset-inline-end: max(var(--gutter), calc((100% - var(--page-max)) / 2));
      z-index: -1;
      width: 400px;
      height: auto;
      transform: translateY(-50%);
      fill: none;
      stroke-linecap: round;
    }
    .dots {
      stroke: var(--color-brand);
      stroke-width: 4;
      opacity: 0.16;
    }
    .way {
      stroke: var(--color-brand);
      stroke-width: 2;
      stroke-dasharray: 0 7;
      opacity: 0.7;
    }
    .plane {
      fill: var(--color-brand);
      opacity: 0.75;
    }
    .crumbs ol {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      margin: 0;
      padding: 0;
      color: var(--color-label);
      font-size: 0.75rem;
      font-weight: 500;
      list-style: none;
    }
    .crumbs li {
      display: inline-flex;
      align-items: center;
    }
    .crumbs li + li::before {
      content: '';
      width: 5px;
      height: 5px;
      margin-inline: var(--space-2) 10px;
      border: solid currentColor;
      border-width: 1.5px 1.5px 0 0;
      transform: rotate(45deg);
    }
    :host-context([dir='rtl']) .crumbs li + li::before {
      transform: rotate(-135deg);
    }
    .crumbs a {
      display: inline-flex;
      align-items: center;
      min-height: 24px;
      color: inherit;
      text-decoration: none;
      transition: color var(--duration-quick) var(--ease-out);
    }
    .crumbs a:hover {
      color: var(--color-accent-text);
      text-decoration: underline;
    }
    .title {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-2) var(--space-4);
    }
    h1 {
      font-size: var(--text-large-title);
      font-weight: 700;
      letter-spacing: -0.02em;
    }
    /* Over a photograph: white words on a dark veil. */
    .photo {
      background: #3b2a2c;
      color: #fff;
    }
    .photo .crumbs ol {
      color: #fff;
    }
    .photo .crumbs a:hover {
      color: #fff;
    }
    .backdrop {
      position: absolute;
      inset: 0;
      z-index: -2;
      width: 100%;
      height: 100%;
      object-fit: cover;
      object-position: 50% 62%;
    }
    .photo::before {
      content: '';
      position: absolute;
      inset: 0;
      z-index: -1;
      background: linear-gradient(90deg, rgb(20 12 14 / 0.78), rgb(20 12 14 / 0.52));
    }
    @media (max-width: 899.98px) {
      .map {
        width: 260px;
        opacity: 0.6;
      }
      .skyline {
        width: 240px;
        opacity: 0.14;
      }
    }
    @media (max-width: 479.98px) {
      .map {
        inset-inline-end: -60px;
      }
    }
    @media print {
      .band {
        border: 0;
        background: none;
      }
      .map,
      .skyline {
        display: none;
      }
    }
  `,
})
export class PageBand {
  readonly heading = input.required<string>();
  /** The pages above this one, after Home. */
  readonly crumbs = input<readonly Crumb[]>([]);
  /** This page in the breadcrumb, where it is not its title. */
  readonly here = input('');
  /** A photograph behind it, in place of the map. */
  readonly photo = input('');
  protected readonly map = map;
  protected readonly skyline = skyline;
  protected readonly stems = stems;
}
