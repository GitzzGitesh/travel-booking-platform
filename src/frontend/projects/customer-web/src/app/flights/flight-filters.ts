import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import {
  type Facet,
  type Facets,
  type OfferFilters,
  activeFilterCount,
  noFilters,
} from './flight-filtering';
import { formatDuration, formatMoney } from './flight-format';

type ListGroup = 'stops' | 'times' | 'carriers' | 'fare';

/** A "maximum" slider over a facet's steps: the last step means no limit. */
interface Range {
  readonly key: 'maxPrice' | 'maxJourneyMinutes';
  readonly label: string;
  readonly max: number;
  readonly index: number;
  readonly valueText: string;
}

/**
 * Filters built from the facets of the current results: checkbox groups, and native range sliders for the maximum
 * price and journey time (each labelled, with its value as text). Shown in the sidebar and the mobile sheet.
 */
@Component({
  selector: 'app-flight-filters',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './flight-filters.html',
  styleUrl: './flight-filters.css',
})
export class FlightFilters {
  readonly facets = input.required<Facets>();
  readonly value = input.required<OfferFilters>();
  /** Keeps ids unique when the panel is rendered twice (sidebar and sheet). */
  readonly idPrefix = input.required<string>();
  /** The sheet has its own dialog heading; the sidebar panel needs one. */
  readonly showHeading = input(true);

  readonly valueChange = output<OfferFilters>();

  protected readonly active = computed(() => activeFilterCount(this.value()));

  protected readonly groups = computed(() => {
    const facets = this.facets();
    return [
      { key: 'stops' as ListGroup, legend: 'Stops', facets: facets.stops as Facet<unknown>[] },
      {
        key: 'times' as ListGroup,
        legend: 'Departure time',
        note: 'Local time at the departure airport',
        facets: facets.times as Facet<unknown>[],
      },
      {
        key: 'carriers' as ListGroup,
        legend: 'Airlines',
        facets: facets.carriers as Facet<unknown>[],
      },
      {
        key: 'fare' as ListGroup,
        legend: 'Fare',
        note: 'As the airline states it',
        facets: facets.fare as Facet<unknown>[],
      },
    ].filter((group) => group.facets.length > 0);
  });

  protected readonly ranges = computed<Range[]>(() => {
    const { price, journey } = this.facets();
    const value = this.value();
    const ranges: Range[] = [];
    if (price) {
      const index = value.maxPrice === null ? -1 : price.steps.indexOf(value.maxPrice);
      const at = index < 0 ? price.steps.length - 1 : index;
      ranges.push({
        key: 'maxPrice',
        label: 'Maximum price',
        max: price.steps.length - 1,
        index: at,
        valueText:
          at === price.steps.length - 1
            ? 'Any price'
            : `Up to ${formatMoney({ amount: price.steps[at], currency: price.currency })}`,
      });
    }
    if (journey) {
      const index =
        value.maxJourneyMinutes === null ? -1 : journey.steps.indexOf(value.maxJourneyMinutes);
      const at = index < 0 ? journey.steps.length - 1 : index;
      ranges.push({
        key: 'maxJourneyMinutes',
        label: 'Maximum journey time',
        max: journey.steps.length - 1,
        index: at,
        valueText:
          at === journey.steps.length - 1
            ? 'Any length'
            : `Up to ${formatDuration(journey.steps[at])}`,
      });
    }
    return ranges;
  });

  protected isChecked(group: ListGroup, value: unknown): boolean {
    return (this.value()[group] as readonly unknown[]).includes(value);
  }

  protected toggle(group: ListGroup, value: unknown, checked: boolean): void {
    const current = this.value()[group] as readonly unknown[];
    const next = checked ? [...current, value] : current.filter((v) => v !== value);
    this.valueChange.emit({ ...this.value(), [group]: next });
  }

  /** The slider's last step is "any": the filter is off there. */
  protected setRange(key: Range['key'], index: number): void {
    const { price, journey } = this.facets();
    const steps: readonly (string | number)[] =
      key === 'maxPrice' ? (price?.steps ?? []) : (journey?.steps ?? []);
    const limit = index >= steps.length - 1 ? null : steps[index];
    this.valueChange.emit({ ...this.value(), [key]: limit });
  }

  protected clear(): void {
    this.valueChange.emit(noFilters);
  }
}
