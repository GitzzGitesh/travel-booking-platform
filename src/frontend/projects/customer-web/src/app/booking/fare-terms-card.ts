import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { type FareTerms, fareLines } from '../flights/fare-terms';
import { PenaltyTimeline } from '../flights/penalty-timeline';
import { Icon, type IconName } from '../ui/icon';

const icons: readonly IconName[] = ['suitcase', 'suitcase', 'seat', 'meal'];

/**
 * What the booked fare includes: bags, seat and meal, as the airline states them, and (in the trip summary) what
 * cancelling or changing it costs over time. Shown only: nothing here is chosen or priced.
 */
@Component({
  selector: 'app-fare-terms-card',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, PenaltyTimeline],
  template: `
    <ul>
      @for (line of included(); track line.label) {
        <li [class]="line.tone">
          <app-icon [name]="line.icon" />
          <span
            >{{ line.label }} <strong>{{ line.text }}</strong></span
          >
        </li>
      }
    </ul>
    @if (departureLocal(); as departure) {
      <div class="timelines">
        <app-penalty-timeline [fare]="fare()" kind="Cancellation" [departureLocal]="departure" />
        <app-penalty-timeline [fare]="fare()" kind="Change" [departureLocal]="departure" />
        @if (fare().penalties?.length) {
          <p>Charges are for all travellers together. Dates are local to the departure airport.</p>
        }
      </div>
    }
  `,
  styles: `
    :host {
      display: grid;
      gap: var(--space-5);
    }
    ul {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(9.5rem, 1fr));
      gap: var(--space-3);
      margin: 0;
      padding: 0;
      list-style: none;
    }
    li {
      display: flex;
      align-items: center;
      gap: var(--space-3);
      padding: var(--space-3);
      border: 1px solid var(--color-hairline);
      border-radius: var(--radius-field);
      font-size: var(--text-footnote);
      color: var(--color-label);
    }
    li app-icon {
      flex: none;
      color: var(--color-accent-text);
    }
    strong {
      display: block;
      color: var(--color-ink);
    }
    .bad app-icon,
    .plain app-icon {
      color: var(--color-muted);
    }
    .timelines {
      display: grid;
      gap: var(--space-5);
    }
    p {
      margin: 0;
      font-size: var(--text-footnote);
      color: var(--color-label);
    }
  `,
})
export class FareTermsCard {
  readonly fare = input.required<FareTerms>();
  /** The first departure: with it, the cancellation and change timelines show as well. */
  readonly departureLocal = input<string | null>(null);

  protected readonly included = computed(() =>
    fareLines(this.fare())
      .slice(0, icons.length)
      .map((line, i) => ({ ...line, icon: icons[i] })),
  );
}
