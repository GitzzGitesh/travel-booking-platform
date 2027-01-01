import { NgTemplateOutlet } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  inject,
  input,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { runMotion } from './motion';

/** One product in the switch: a search here, or one not offered yet. */
type ProductTab =
  | { readonly kind: 'search'; readonly id: 'flights' | 'hotels'; readonly route: string }
  | { readonly kind: 'soon' };

interface Product {
  readonly label: string;
  readonly tab: ProductTab;
  /** Icon paths in a 24-unit box: `fill` is the tinted shape, `lines` the outline drawn over it. */
  readonly fill: string;
  readonly lines: string;
}

/**
 * The products, as the switch shows them. Flights and hotels are searched here; the others (villas and homestays,
 * holiday packages, visas, travel insurance) are not booked here yet, so they show as coming soon, with no link.
 */
const products: readonly Product[] = [
  {
    label: 'Flights',
    tab: { kind: 'search', id: 'flights', route: '/' },
    fill: 'M17.8 19.2 16 11l3.5-3.5C21 6 21.5 4 21 3c-1-.5-3 0-4.5 1.5L13 8 4.8 6.2c-.5-.1-.9.1-1.1.5l-.3.5c-.2.5-.1 1 .3 1.3L9 12l-2 3H4l-1 1 3 2 2 3 1-1v-3l3-2 3.5 5.3c.3.4.8.5 1.3.3l.5-.2c.4-.3.6-.7.5-1.2z',
    lines: '',
  },
  {
    label: 'Hotels',
    tab: { kind: 'search', id: 'hotels', route: '/hotels' },
    fill: 'M4 21V4.5a1 1 0 0 1 1-1h9a1 1 0 0 1 1 1V21z',
    lines:
      'M15 9.5h4a1 1 0 0 1 1 1V21M2 21h20M8 21v-3h3v3M7.5 7.5h1M10.5 7.5h1M7.5 11h1M10.5 11h1M7.5 14.5h1M10.5 14.5h1',
  },
  {
    label: 'Villas and homestays',
    tab: { kind: 'soon' },
    fill: 'M4 10.5 12 4l8 6.5V20a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1z',
    lines: 'M2 12 12 3.8 22 12M10 21v-5h4v5M16.5 6.5V4h2v4.2',
  },
  {
    label: 'Holiday packages',
    tab: { kind: 'soon' },
    fill: 'M12 4a8 8 0 0 1 8 8H4a8 8 0 0 1 8-8z',
    lines: 'M12 2.5V4M12 12v6.5a2 2 0 0 1-4 0M8 12c0-3.5 1.6-6.4 4-8 2.4 1.6 4 4.5 4 8',
  },
  {
    label: 'Visa',
    tab: { kind: 'soon' },
    fill: 'M6 3h11a1.5 1.5 0 0 1 1.5 1.5v15A1.5 1.5 0 0 1 17 21H6z',
    lines: 'M6 3v18M15 10a3 3 0 1 1-6 0 3 3 0 0 1 6 0M9.5 16h5',
  },
  {
    label: 'Travel insurance',
    tab: { kind: 'soon' },
    fill: 'M12 3 5 6v5.5c0 4.4 3 8.2 7 9.5 4-1.3 7-5.1 7-9.5V6z',
    lines: 'm9 12 2 2 4-4',
  },
];

/**
 * The top of both search pages, laid out like the travel sites customers know: a bright travel photograph (Paris for
 * flights, a hotel room for hotels) fills the band under the frosted header, washed to white at the top and fading into
 * the canvas at the foot; the product switch (a glass pill bar) overlaps the search card's top edge, and the card
 * (projected) holds the search, whose button sits on its bottom edge. The page's large title sits above the switch on
 * a frosted chip, so it reads at full contrast whatever the photograph shows.
 */
@Component({
  selector: 'app-search-hero',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [NgTemplateOutlet, RouterLink],
  template: `
    <section class="hero" aria-labelledby="search-heading">
      <div class="backdrop" aria-hidden="true">
        <img
          [src]="'/images/hero/' + product() + '-1280.webp'"
          [attr.srcset]="
            '/images/hero/' +
            product() +
            '-1280.webp 1280w, /images/hero/' +
            product() +
            '-2000.webp 2000w'
          "
          sizes="100vw"
          alt=""
          width="2000"
          height="1100"
          fetchpriority="high"
          decoding="async"
        />
      </div>

      <div class="page">
        <h1 id="search-heading" class="visually-hidden">{{ heading() }}</h1>

        <nav class="product-tabs" aria-label="Search for">
          <ul>
            @for (item of products; track item.label) {
              <li>
                @switch (item.tab.kind) {
                  @case ('search') {
                    @let tab = asSearch(item.tab);
                    <a
                      class="pill-link"
                      [routerLink]="tab.route"
                      [class.active]="product() === tab.id"
                      [attr.aria-current]="product() === tab.id ? 'page' : null"
                    >
                      @if (product() === tab.id) {
                        <span class="pill-thumb" aria-hidden="true"></span>
                      }
                      <ng-container *ngTemplateOutlet="icon; context: { $implicit: item }" />
                      <span class="label">{{ item.label }}</span>
                    </a>
                  }
                  @case ('soon') {
                    <span class="pill-link soon">
                      <ng-container *ngTemplateOutlet="icon; context: { $implicit: item }" />
                      <span class="label">{{ item.label }}</span>&ngsp;<span class="badge"
                        >Soon</span
                      >
                    </span>
                  }
                }
              </li>
            }
          </ul>
        </nav>

        <ng-content />
      </div>
    </section>

    <ng-template #icon let-item>
      <svg class="product-icon" viewBox="0 0 24 24" aria-hidden="true">
        <path class="fill" [attr.d]="item.fill" />
        @if (item.lines) {
          <path [attr.d]="item.lines" />
        }
      </svg>
    </ng-template>
  `,
  styles: `
    .hero {
      position: relative;
      /* The photograph runs up under the site header, to the top of the window. */
      margin-block-start: calc(-1 * var(--header-height));
      padding-block: calc(var(--header-height) + clamp(var(--space-7), 6vw, 6rem)) var(--space-9);
    }

    /* The bright photograph fills the band, up behind the transparent header, and fades into the canvas at its foot. */
    .backdrop {
      position: absolute;
      inset: 0;
      overflow: hidden;
      background: var(--color-canvas);
    }

    .backdrop img {
      display: block;
      width: 100%;
      height: 100%;
      object-fit: cover;
      object-position: center;
    }

    .backdrop::after {
      content: '';
      position: absolute;
      inset: 0;
      /* No wash at the top; the last 120px fade into the page so there is no hard edge. */
      background: linear-gradient(
        to bottom,
        transparent calc(100% - 120px),
        var(--color-canvas) 100%
      );
    }

    .page {
      position: relative;
    }

    /*
     * The product switch: an opaque white pill bar (the card under it is the glass), centred, overlapping the card's
     * top edge (the card leaves room for it). Its links are the shared pill links (styles.css). It wraps rather than
     * scrolls, so every product stays in view; phones get a grid of three.
     */
    .product-tabs {
      position: relative;
      z-index: 1;
      width: fit-content;
      max-width: calc(100% - 2 * var(--space-6));
      margin: 0 auto calc(-1 * var(--switch-overlap));
      /* A pill on one row (56px high); a rounded bar if it wraps. */
      border-radius: 28px;
      background: var(--color-surface);
      box-shadow:
        0 0 0 1px var(--color-hairline),
        var(--shadow-card);
    }

    .product-tabs ul {
      display: flex;
      flex-wrap: wrap;
      justify-content: center;
      gap: 2px;
      margin: 0;
      padding: 6px;
      list-style: none;
    }

    .product-tabs li {
      display: flex;
      flex: none;
    }

    .product-tabs .soon {
      font-weight: 500;
      cursor: default;
    }

    /* Part of the item's text ("Villas and homestays Soon"). */
    .product-tabs .soon .badge {
      background: var(--color-tint-hover);
    }

    @media (max-width: 639.98px) {
      .hero {
        padding-block: calc(var(--header-height) + var(--space-5)) var(--space-6);
      }

      .product-tabs {
        width: auto;
        max-width: none;
        border-radius: var(--radius-card);
      }

      .product-tabs ul {
        display: grid;
        grid-template-columns: repeat(3, minmax(0, 1fr));
      }

      .product-tabs .pill-link {
        flex-direction: column;
        justify-content: center;
        gap: 2px;
        padding: var(--space-2) var(--space-1);
        border-radius: var(--radius-md);
        font-size: var(--text-xs);
        text-align: center;
        white-space: normal;
      }

      .product-tabs .soon .badge {
        padding-block: 0;
      }
    }
  `,
})
export class SearchHero {
  readonly product = input.required<'flights' | 'hotels'>();
  readonly heading = input.required<string>();

  protected readonly products = products;

  constructor() {
    const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    const destroyRef = inject(DestroyRef);
    // The photograph leaves at four fifths of the page's speed (ADR 0055). Only while scrolling, never on phones: the
    // frosted search card above it is redrawn as it moves.
    afterNextRender(() =>
      runMotion(
        host,
        destroyRef,
        ({ gsap }, { lite }) => {
          if (lite) {
            return;
          }
          gsap.to('.backdrop img', {
            yPercent: 20,
            ease: 'none',
            scrollTrigger: {
              trigger: '.hero',
              start: 'top top',
              end: 'bottom top',
              scrub: true,
            },
          });
        },
        { afterScroll: true },
      ),
    );
  }

  protected asSearch(tab: ProductTab): Extract<ProductTab, { kind: 'search' }> {
    return tab as Extract<ProductTab, { kind: 'search' }>;
  }
}
