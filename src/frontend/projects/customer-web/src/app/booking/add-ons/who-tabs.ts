import { ChangeDetectionStrategy, Component, input, model } from '@angular/core';

/** Whose extra is being chosen, and on which flight (shown only when there is more than one). */
@Component({
  selector: 'app-who-tabs',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (flights().length > 1) {
      <div class="tabs" role="group" aria-label="Flight">
        @for (name of flights(); track $index; let i = $index) {
          <button type="button" [attr.aria-pressed]="flight() === i" (click)="flight.set(i)">
            {{ name }}
          </button>
        }
      </div>
    }
    <div class="tabs" role="group" aria-label="Traveller">
      @for (person of travellers(); track $index; let i = $index) {
        <button type="button" [attr.aria-pressed]="traveller() === i" (click)="traveller.set(i)">
          <span class="who">{{ person.name }}</span>
          <small>{{ person.chosen }}</small>
        </button>
      }
    </div>
  `,
  styles: `
    :host {
      display: grid;
      gap: var(--space-3);
      min-width: 0;
    }
    .tabs {
      display: flex;
      gap: var(--space-2);
      padding: 3px;
      margin: -3px;
      overflow-x: auto;
      scrollbar-width: thin;
    }
    button {
      display: grid;
      flex: none;
      align-content: center;
      min-height: var(--tap);
      max-width: 14rem;
      padding: var(--space-1) var(--space-4);
      border: 1.5px solid var(--color-line);
      border-radius: var(--radius-field);
      background: var(--color-surface);
      color: var(--color-ink);
      font-weight: 600;
      text-align: start;
      cursor: pointer;
    }
    button[aria-pressed='true'] {
      border-color: var(--color-brand);
      background: var(--color-field-focus);
    }
    button:focus-visible {
      outline: 2px solid var(--color-focus);
      outline-offset: 1px;
    }
    .who {
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    small {
      font-size: var(--text-footnote);
      font-weight: 500;
      color: var(--color-label);
    }
  `,
})
export class WhoTabs {
  readonly flights = input<readonly string[]>([]);
  readonly travellers = input.required<readonly { name: string; chosen: string }[]>();
  readonly flight = model.required<number>();
  readonly traveller = model.required<number>();
}
