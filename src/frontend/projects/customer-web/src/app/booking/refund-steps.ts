import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { RefundSummaryResponse } from '@travel-booking/api-client';
import { instantDate } from '../flights/flight-format';

interface Step {
  readonly label: string;
  readonly note: string;
  readonly state: 'done' | 'now' | 'later';
}

/** A refund as its steps, from the status our team's work gives it: opened, processed, sent back. */
export function refundSteps(refund: RefundSummaryResponse): Step[] {
  const opened: Step = { label: 'Opened', note: instantDate(refund.openedAt), state: 'done' };
  switch (refund.status) {
    case 'Refunded':
      return [
        opened,
        { label: 'Processed', note: '', state: 'done' },
        {
          label: 'Sent to your card',
          note: refund.refundedAt ? instantDate(refund.refundedAt) : '',
          state: 'done',
        },
      ];
    case 'NoRefund':
      return [opened, { label: 'Closed', note: 'Nothing to refund', state: 'done' }];
    case 'Delayed':
      return [
        opened,
        { label: 'Delayed', note: 'Our team will contact you', state: 'now' },
        { label: 'Sent to your card', note: '', state: 'later' },
      ];
    default:
      return [
        opened,
        { label: 'Processing', note: 'With our team', state: 'now' },
        { label: 'Sent to your card', note: '', state: 'later' },
      ];
  }
}

@Component({
  selector: 'app-refund-steps',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ol aria-label="Refund progress">
      @for (step of steps(); track step.label) {
        <li [class]="step.state" [attr.aria-current]="step.state === 'now' ? 'step' : null">
          <strong>{{ step.label }}</strong>
          @if (step.state === 'later') {
            <span class="visually-hidden">not yet</span>
          }
          <small>{{ step.note }}</small>
        </li>
      }
    </ol>
  `,
  styles: `
    :host {
      display: block;
      width: 100%;
    }
    ol {
      display: grid;
      grid-auto-flow: column;
      grid-auto-columns: 1fr;
      margin: 0;
      padding: 0;
      list-style: none;
    }
    li {
      position: relative;
      display: grid;
      align-content: start;
      padding-block-start: 22px;
      padding-inline-end: var(--space-2);
    }
    li::before {
      content: '';
      position: absolute;
      inset-block-start: 2px;
      inset-inline-start: 0;
      z-index: 1;
      width: 14px;
      height: 14px;
      border: 2px solid var(--color-brand);
      border-radius: 50%;
      background: var(--color-surface);
    }
    li:not(:last-child)::after {
      content: '';
      position: absolute;
      inset-block-start: 8px;
      inset-inline: 0;
      height: 2px;
      background: var(--color-hairline);
    }
    .done::before {
      background: var(--color-brand);
    }
    .done:not(:last-child)::after {
      background: var(--color-brand);
    }
    .later::before {
      border-color: var(--color-line-strong);
    }
    .later {
      color: var(--color-muted);
    }
    small {
      color: var(--color-muted);
    }
  `,
})
export class RefundSteps {
  readonly refund = input.required<RefundSummaryResponse>();
  protected readonly steps = computed(() => refundSteps(this.refund()));
}
