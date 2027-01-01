import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';

export interface BookingStep {
  readonly id: string;
  readonly label: string;
}

/**
 * Where the customer is in the booking, in view while they scroll: each step fills as it is done and a plane flies to the
 * current one. A finished step leads back to it; a later one is reached only by completing those before.
 */
@Component({
  selector: 'app-booking-steps',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <span class="plane" aria-hidden="true"></span>
    <ol aria-label="Booking progress">
      @for (step of steps(); track step.id; let i = $index) {
        <li
          [class.done]="i < at() || finished()"
          [attr.aria-current]="i === at() ? 'step' : null"
          [style.--i]="i"
        >
          @if (i < at() && !finished()) {
            <button type="button" [disabled]="locked()" (click)="back.emit(step.id)">
              {{ step.label }}<span class="visually-hidden"> (done, go back)</span>
            </button>
          } @else {
            <span
              >{{ step.label }}
              @if (finished()) {
                <span class="visually-hidden">(done)</span>
              }
            </span>
          }
        </li>
      }
    </ol>
  `,
  styleUrl: './booking-steps.css',
  host: { '[style.--n]': 'steps().length', '[style.--at]': 'at()' },
})
export class BookingSteps {
  readonly steps = input.required<readonly BookingStep[]>();
  readonly current = input.required<string>();
  /** Booked: every step is behind the customer. */
  readonly finished = input(false);
  /** Something is being sent: nobody leaves the step meanwhile. */
  readonly locked = input(false);
  readonly back = output<string>();

  protected readonly at = computed(() =>
    Math.max(
      0,
      this.steps().findIndex((step) => step.id === this.current()),
    ),
  );
}
