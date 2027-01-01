import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  effect,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import {
  Api,
  searchFlightDateFares,
  type DateFareResponse,
  type FlightSearchRequest,
} from '@travel-booking/api-client';
import { shortLabel } from '../ui/calendar';
import { formatMoney } from './flight-format';

/**
 * The lowest price on the seven days around the departure, from the server (ADR 0056). Choosing a day searches it. Only
 * a help: when the supplier has no such prices, or they cannot be read, the strip is not there and nothing else changes.
 */
@Component({
  selector: 'app-date-strip',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (dates(); as dates) {
      @if (dates.length > 1) {
        <section aria-label="Prices on nearby dates">
          <ol #row>
            @for (day of dates; track day.departureDate; let index = $index) {
              @let current = day.departureDate === query().departureDate;
              <li [style.--i]="index">
                <button
                  type="button"
                  [class.current]="current"
                  [attr.aria-current]="current ? 'date' : null"
                  [disabled]="!day.fromPrice && !current"
                  (click)="choose(day)"
                >
                  <span class="day">{{ label(day.departureDate) }}</span>
                  @if (day.fromPrice; as price) {
                    <span class="from"
                      ><span class="word">from </span
                      ><strong class="tabular">{{ money(price) }}</strong></span
                    >
                  } @else {
                    <span class="from">No fare</span>
                  }
                </button>
              </li>
            }
          </ol>
        </section>
      }
    } @else if (!failed()) {
      <div class="waiting skeleton" aria-hidden="true"></div>
    }
  `,
  styles: `
    :host {
      display: block;
      min-width: 0;
      margin-block-end: var(--space-4);
    }
    .waiting {
      height: 4.25rem;
      border-radius: var(--radius-card);
    }
    ol {
      display: grid;
      grid-template-columns: repeat(7, minmax(6.5rem, 1fr));
      gap: var(--space-2);
      margin: 0;
      padding: 2px 2px var(--space-2);
      overflow-x: auto;
      list-style: none;
      scrollbar-width: none;
    }
    li {
      animation: day-arrive var(--duration-arrive) var(--ease-out) calc(var(--i) * 40ms) both;
    }
    @keyframes day-arrive {
      from {
        opacity: 0;
        transform: translateY(8px);
      }
    }
    button {
      position: relative;
      isolation: isolate;
      overflow: hidden;
      display: grid;
      align-content: center;
      width: 100%;
      min-height: 4rem;
      padding: var(--space-2);
      border: 1px solid var(--color-hairline);
      border-radius: var(--radius-field);
      background: var(--color-surface);
      color: var(--color-ink);
      font: inherit;
      text-align: center;
      cursor: pointer;
      transition: border-color var(--duration-quick) var(--ease-out);
    }
    button::before {
      content: '';
      position: absolute;
      z-index: -1;
      inset: 0;
      background: var(--color-field-focus);
      transform: scaleX(0);
      transform-origin: left;
      transition: transform var(--duration-sweep-fill) var(--ease-smooth);
    }
    button.current {
      border-color: var(--color-brand);
      box-shadow: inset 0 0 0 1px var(--color-brand);
    }
    button.current::before {
      transform: none;
    }
    @media (hover: hover) {
      button:hover:not(:disabled) {
        border-color: var(--color-brand);
      }
      button:hover:not(:disabled)::before {
        transform: none;
      }
    }
    button:disabled {
      cursor: default;
      color: var(--color-label);
    }
    .day {
      font-size: var(--text-footnote);
      font-weight: 600;
    }
    .from {
      font-size: var(--text-sm);
    }
    .word {
      font-size: var(--text-xs);
      color: var(--color-label);
    }
    @media (max-width: 1100px) {
      .word {
        position: absolute;
        width: 1px;
        height: 1px;
        overflow: hidden;
        clip-path: inset(50%);
      }
    }
    @media (prefers-reduced-motion: reduce) {
      li {
        animation: none;
      }
    }
  `,
})
export class DateStrip {
  /** The search the results below are for. */
  readonly query = input.required<FlightSearchRequest>();
  /** The departure date to search instead. */
  readonly pick = output<string>();

  private readonly api = inject(Api);
  private readonly injector = inject(Injector);
  private readonly row = viewChild<ElementRef<HTMLElement>>('row');
  protected readonly dates = signal<readonly DateFareResponse[] | null>(null);
  protected readonly failed = signal(false);
  protected readonly label = shortLabel;
  protected readonly money = formatMoney;

  constructor() {
    effect(() => void this.load(this.query()));
  }

  protected choose(day: DateFareResponse): void {
    if (day.departureDate !== this.query().departureDate) {
      this.pick.emit(day.departureDate);
    }
  }

  private async load(query: FlightSearchRequest): Promise<void> {
    try {
      const answer = await this.api.invoke(searchFlightDateFares, { body: query });
      if (query === this.query()) {
        this.dates.set(answer.dates);
        afterNextRender(() => this.centre(), { injector: this.injector });
      }
    } catch {
      this.failed.set(true);
    }
  }

  /** On a narrow screen the row scrolls: the day being shown starts in the middle of it. */
  private centre(): void {
    const row = this.row()?.nativeElement;
    const current = row?.querySelector<HTMLElement>('.current')?.parentElement;
    if (row && current) {
      row.scrollLeft =
        current.offsetLeft - row.offsetLeft - (row.clientWidth - current.offsetWidth) / 2;
    }
  }
}
