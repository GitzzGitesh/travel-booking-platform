import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { FlightFareResponse } from '@travel-booking/api-client';
import { fareFacts } from './flight-format';

/** What the fare includes (baggage, refund, changes), each led by a small Lucide icon. Nothing when nothing is stated. */
@Component({
  selector: 'app-fare-facts',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (facts().length) {
      <ul aria-label="Fare includes">
        @for (fact of facts(); track fact.kind) {
          <li>
            <svg class="icon" viewBox="0 0 24 24" aria-hidden="true">
              @switch (fact.kind) {
                @case ('baggage') {
                  <path
                    d="M6 20a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2M8 18V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v14M10 20h4"
                  />
                  <circle cx="16" cy="20" r="2" />
                  <circle cx="8" cy="20" r="2" />
                }
                @case ('refund') {
                  <path d="M9 14 4 9l5-5" />
                  <path d="M4 9h10.5a5.5 5.5 0 0 1 0 11H11" />
                }
                @case ('change') {
                  <rect x="3" y="4" width="18" height="18" rx="2" />
                  <path d="M8 2v4M16 2v4M3 10h18" />
                }
              }
            </svg>
            {{ fact.text }}
          </li>
        }
      </ul>
    }
  `,
  styles: `
    ul {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-2) var(--space-4);
      margin: 0;
      padding: 0;
      list-style: none;
      font-size: var(--text-footnote);
      font-weight: 500;
      color: var(--color-label);
    }
    li {
      display: inline-flex;
      align-items: center;
      gap: 0.375rem;
    }
    .icon {
      flex: none;
      width: 1.125rem;
      height: 1.125rem;
      color: var(--color-accent-text);
      fill: rgb(242 96 12 / 0.12);
    }
  `,
})
export class FareFacts {
  readonly fare = input.required<FlightFareResponse>();
  protected readonly facts = computed(() => fareFacts(this.fare()));
}
