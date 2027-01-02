import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { FarePenaltyKind } from '@travel-booking/api-client';
import { type FareTerms, localMoment, penaltyPeriods } from './fare-terms';

/**
 * What cancelling or changing costs from now until departure: a line through the fare's periods, green to amber to red,
 * with each period's charge in words above it and the moment it ends below. The amounts are the server's, for every
 * traveller together. Nothing when the airline states no periods.
 */
@Component({
  selector: 'app-penalty-timeline',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (periods().length) {
      <h3>{{ heading() }}</h3>
      <ol [style.--n]="periods().length">
        @for (period of periods(); track $index; let index = $index; let last = $last) {
          <li [class]="period.level" [style.--i]="index">
            <strong class="charge tabular">{{ period.charge }}</strong>
            <span class="bar" aria-hidden="true"></span>
            <span class="until"
              ><span class="visually-hidden">until </span
              >{{ period.untilLocal ? moment(period.untilLocal) : departure() }}
              @if (last) {
                <span class="end">Departure</span>
              } @else {
                <span class="end">{{ period.untilHours }} h before</span>
              }
            </span>
          </li>
        }
      </ol>
    }
  `,
  styles: `
    :host {
      display: block;
      container-type: inline-size;
    }
    h3 {
      margin-block-end: var(--space-3);
      font-size: var(--text-footnote);
      font-weight: 600;
      color: var(--color-ink);
    }
    ol {
      display: grid;
      grid-template-columns: repeat(var(--n), minmax(0, 1fr));
      margin: 0;
      padding: 0;
      list-style: none;
    }
    li {
      --tone: var(--color-success);
      display: grid;
      grid-template-rows: subgrid;
      grid-row: span 3;
      row-gap: var(--space-2);
      min-width: 0;
    }
    li.fee {
      --tone: #f5a524;
    }
    li.high {
      --tone: #ee6c1b;
    }
    li.none {
      --tone: #d92d20;
    }
    .charge {
      padding-inline-end: var(--space-2);
      font-size: var(--text-sm);
      font-weight: 700;
      align-self: end;
      overflow-wrap: anywhere;
    }
    .bar {
      position: relative;
      height: 6px;
      margin-inline-end: 3px;
      border-radius: 3px;
      background: var(--tone);
      transform-origin: left;
      animation: timeline-grow 420ms var(--ease-smooth) calc(var(--i) * 120ms) both;
    }
    :host-context([dir='rtl']) .bar {
      transform-origin: right;
    }
    /* The date point that ends the period. */
    .bar::after {
      content: '';
      position: absolute;
      inset-inline-end: -3px;
      inset-block-start: 50%;
      width: 14px;
      height: 14px;
      border: 3px solid var(--tone);
      border-radius: 50%;
      background: var(--color-surface);
      translate: 0 -50%;
    }
    .until {
      display: grid;
      padding-inline-start: var(--space-2);
      font-size: var(--text-xs);
      text-align: end;
      color: var(--color-label);
    }
    .end {
      font-weight: 600;
      color: var(--color-ink);
    }
    @keyframes timeline-grow {
      from {
        transform: scaleX(0);
      }
    }
    /* Too narrow for the periods side by side: one under the other, so no charge or date runs into the next. */
    @container (max-width: 30rem) {
      ol {
        grid-template-columns: minmax(0, 1fr);
      }
      li {
        grid-template-rows: none;
        grid-template-columns: 6px minmax(0, 1fr) auto;
        grid-row: auto;
        column-gap: var(--space-4);
        align-items: center;
        padding-block-end: var(--space-3);
      }
      .bar {
        grid-row: 1;
        grid-column: 1;
        align-self: stretch;
        height: auto;
        min-height: 2.75rem;
        margin: 0;
        transform-origin: top;
        animation-name: timeline-drop;
      }
      :host-context([dir='rtl']) .bar {
        transform-origin: top;
      }
      .bar::after {
        inset-block: auto -3px;
        inset-inline: auto;
        left: 50%;
        translate: -50% 0;
      }
      .charge {
        align-self: center;
      }
    }
    @keyframes timeline-drop {
      from {
        transform: scaleY(0);
      }
    }
    @media (prefers-reduced-motion: reduce) {
      .bar {
        animation: none;
      }
    }
  `,
})
export class PenaltyTimeline {
  readonly fare = input.required<FareTerms>();
  readonly kind = input.required<FarePenaltyKind>();
  /** The first flight's local departure time. */
  readonly departureLocal = input.required<string>();

  protected readonly periods = computed(() => penaltyPeriods(this.fare(), this.kind()));
  protected readonly heading = computed(() =>
    this.kind() === 'Cancellation' ? 'If you cancel' : 'If you change your date',
  );
  protected readonly departure = computed(() => localMoment(this.departureLocal()));
  protected readonly moment = localMoment;
}
