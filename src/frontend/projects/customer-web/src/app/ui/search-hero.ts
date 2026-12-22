import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';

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
 * The top of both search pages, laid out like the travel sites customers know: the travel photograph fills the band
 * (the site header is see-through over it until the page scrolls), the product switch (a wide white card of icons)
 * overlaps the search pass's top edge, and the pass (projected) holds the search, whose button sits on its bottom edge.
 * The photograph ends soon after, so the next section already shows on the first screen.
 */
@Component({
  selector: 'app-search-hero',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [NgTemplateOutlet, RouterLink],
  template: `
    <section class="hero" aria-labelledby="search-heading">
      <div class="backdrop" aria-hidden="true">
        <img
          src="/images/hero-airport.jpg"
          alt=""
          width="2000"
          height="1333"
          fetchpriority="high"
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
                      [routerLink]="tab.route"
                      [class.active]="product() === tab.id"
                      [attr.aria-current]="product() === tab.id ? 'page' : null"
                    >
                      <ng-container *ngTemplateOutlet="icon; context: { $implicit: item }" />
                      <span class="label">{{ item.label }}</span>
                    </a>
                  }
                  @case ('soon') {
                    <span class="soon">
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
      /* The photograph runs up under the site header, which is see-through over it. */
      margin-block-start: calc(-1 * var(--header-height));
      padding-block: calc(var(--header-height) + var(--space-5)) var(--space-8);
    }

    /* The photograph fills the band; the scrim darkens it for the header's white words and the photo's edges. */
    .backdrop {
      position: absolute;
      inset: 0;
      overflow: hidden;
      background: var(--color-night);
    }

    .backdrop img {
      width: 100%;
      height: 100%;
      object-fit: cover;
      object-position: 50% 35%;
    }

    .backdrop::after {
      content: '';
      position: absolute;
      inset: 0;
      background: linear-gradient(
        to bottom,
        color-mix(in srgb, var(--color-night) 75%, transparent) 0,
        color-mix(in srgb, var(--color-night) 70%, transparent) var(--header-height),
        color-mix(in srgb, var(--color-night) 30%, transparent) 60%,
        color-mix(in srgb, var(--color-night) 55%, transparent) 100%
      );
    }

    .page {
      position: relative;
    }

    /*
     * The product switch: a wide white card of icons, centred, overlapping the pass's top edge (the pass leaves room
     * for it). The chosen product has an orange label and the orange rule; the others lift their icon on hover. It
     * wraps rather than scrolls, so every product stays in view and no focus ring is clipped; phones get two rows.
     */
    .product-tabs {
      position: relative;
      z-index: 1;
      width: fit-content;
      max-width: calc(100% - 2 * var(--space-6));
      margin: 0 auto calc(-1 * var(--switch-overlap));
      border-radius: var(--radius-lg);
      background: var(--color-surface);
      box-shadow: var(--shadow-md);
    }

    .product-tabs ul {
      display: flex;
      flex-wrap: wrap;
      justify-content: center;
      gap: var(--space-1);
      margin: 0;
      padding: var(--space-2) var(--space-4) 0;
      list-style: none;
    }

    .product-tabs li {
      display: flex;
      flex: none;
    }

    .product-tabs a,
    .product-tabs .soon {
      position: relative;
      display: grid;
      grid-template-rows: auto auto 1fr;
      justify-items: center;
      align-content: start;
      gap: var(--space-1);
      width: 6.75rem;
      padding: var(--space-2) var(--space-2) var(--space-3);
      border-radius: var(--radius-md) var(--radius-md) 0 0;
      color: var(--color-muted);
      font-size: var(--text-sm);
      font-weight: 600;
      line-height: 1.25;
      text-align: center;
      text-decoration: none;
      transition:
        color var(--duration-quick) var(--ease-out),
        background-color var(--duration-quick) var(--ease-out);
    }

    .product-tabs a::after {
      content: '';
      position: absolute;
      inset-inline: var(--space-3);
      inset-block-end: 0;
      height: 3px;
      border-radius: 3px 3px 0 0;
      background: var(--color-brand);
      transform: scaleX(0);
      transition: transform var(--duration-base) var(--ease-out);
    }

    .product-tabs a:hover {
      background: var(--color-canvas);
      color: var(--color-ink);
    }

    .product-tabs a:hover::after {
      transform: scaleX(0.4);
    }

    .product-tabs a.active {
      color: var(--color-accent-text);
      font-weight: 700;
    }

    .product-tabs a.active::after {
      transform: scaleX(1);
    }

    .product-tabs .soon {
      color: var(--color-muted);
      font-weight: 500;
      cursor: default;
    }

    /* Under the label, so it never covers the icon; it is part of the item's text ("Villas and homestays Soon"). */
    .product-tabs .soon .badge {
      align-self: start;
      padding-block: 0;
      font-size: var(--text-xs);
    }

    .product-icon {
      width: 2.25rem;
      height: 2.25rem;
      fill: none;
      stroke: var(--color-ink);
      stroke-width: 1.5;
      stroke-linecap: round;
      stroke-linejoin: round;
      transition: transform var(--duration-base) var(--ease-out);
    }

    .product-icon .fill {
      fill: var(--color-surface);
      transition: fill var(--duration-quick) var(--ease-out);
    }

    .product-tabs a:hover .product-icon {
      transform: translateY(-3px);
    }

    .product-tabs a:hover .product-icon .fill {
      fill: var(--color-brand-soft);
    }

    .product-tabs a.active .product-icon {
      stroke: var(--color-accent-text);
    }

    .product-tabs a.active .product-icon .fill {
      fill: var(--color-brand-line);
    }

    .product-tabs .soon .product-icon {
      stroke: var(--color-muted);
    }

    @media (max-width: 639.98px) {
      .hero {
        padding-block: calc(var(--header-height) + var(--space-4)) var(--space-6);
      }

      .product-tabs {
        width: auto;
        max-width: none;
      }

      .product-tabs ul {
        display: grid;
        grid-template-columns: repeat(3, minmax(0, 1fr));
        padding-inline: var(--space-2);
      }

      .product-tabs a,
      .product-tabs .soon {
        width: auto;
        font-size: var(--text-xs);
      }

      .product-icon {
        width: 1.875rem;
        height: 1.875rem;
      }
    }
  `,
})
export class SearchHero {
  readonly product = input.required<'flights' | 'hotels'>();
  readonly heading = input.required<string>();

  protected readonly products = products;

  protected asSearch(tab: ProductTab): Extract<ProductTab, { kind: 'search' }> {
    return tab as Extract<ProductTab, { kind: 'search' }>;
  }
}
