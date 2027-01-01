import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { otherRoutesFrom, type LandingRoute } from './landing-routes';

/**
 * What a route's page says under the filled-in search (CUS-25): how the search works for this route, and the other
 * routes from the same city. Facts only: no price, no frequency, no claim about the airlines that fly it.
 */
@Component({
  selector: 'app-landing-intro',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <section aria-labelledby="landing-heading">
      <h2 id="landing-heading">{{ route().from.city }} to {{ route().to.city }}</h2>
      <p>
        Choose your dates to see flights from {{ route().from.city }} ({{ route().from.code }}) to
        {{ route().to.city }} ({{ route().to.code }}). Departure and arrival times are shown in each
        airport's local time, and the fare is checked again with the airline before you pay.
      </p>
      @if (others().length) {
        <h3>Other flights from {{ route().from.city }}</h3>
        <ul>
          @for (other of others(); track other.slug) {
            <li>
              <a class="btn btn-outline btn-sm" [routerLink]="['/flights', other.slug]"
                ><span class="visually-hidden">{{ other.from.city }} to </span
                >{{ other.to.city }}</a
              >
            </li>
          }
        </ul>
      }
    </section>
  `,
  styles: `
    :host {
      display: block;
      margin-block-end: var(--section-gap);
    }

    section {
      display: grid;
      gap: var(--space-4);
    }

    h2 {
      font-size: var(--text-title);
      font-weight: 700;
      letter-spacing: -0.02em;
    }

    h3 {
      font-size: var(--text-headline);
      font-weight: 600;
    }

    p {
      max-width: 65ch;
      color: var(--color-muted);
    }

    ul {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-2);
      margin: 0;
      padding: 0;
      list-style: none;
    }
  `,
})
export class LandingIntro {
  readonly route = input.required<LandingRoute>();
  protected readonly others = computed(() => otherRoutesFrom(this.route()));
}
