import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  inject,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { closeOnBackdropClick, openSheet } from '../ui/dialog';

export interface TravellerName {
  readonly given: string;
  readonly surname: string;
}

/** The last look at the names before they are sent: a name that differs from the passport can stop a boarding. */
@Component({
  selector: 'app-name-check',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <dialog
      #dialog
      class="modal-sheet centred"
      aria-labelledby="name-check-heading"
      aria-describedby="name-check-why"
      (click)="closeOnBackdropClick($event)"
    >
      <h2 #heading id="name-check-heading" tabindex="-1">Name exactly as on passport?</h2>
      <p id="name-check-why">
        Airlines can refuse boarding, or charge for a correction, when a name differs.
      </p>
      <ul>
        @for (name of names(); track $index) {
          <li [style.--i]="$index">
            <span class="number" aria-hidden="true">{{ $index + 1 }}</span>
            <dl>
              <div>
                <dt>Given names</dt>
                <dd>{{ name.given }}</dd>
              </div>
              <div>
                <dt>Surname</dt>
                <dd>{{ name.surname }}</dd>
              </div>
            </dl>
          </li>
        }
      </ul>
      <div class="actions">
        <button type="button" class="btn btn-outline" (click)="edit()">Edit</button>
        <button type="button" class="btn btn-primary" (click)="confirm()">Confirm</button>
      </div>
    </dialog>
  `,
  styles: `
    dialog {
      width: 100%;
      max-width: min(480px, calc(100vw - 2 * var(--space-4)));
      padding: var(--space-6);
    }
    h2 {
      font-size: var(--text-title);
      font-weight: 700;
    }
    h2:focus {
      outline: none;
    }
    p {
      margin-block: var(--space-2) var(--space-4);
      color: var(--color-label);
    }
    ul {
      display: grid;
      gap: var(--space-3);
      max-height: 45dvh;
      margin: 0;
      padding: 0;
      overflow-y: auto;
      list-style: none;
    }
    li {
      display: flex;
      align-items: center;
      gap: var(--space-4);
      padding: var(--space-3) var(--space-4);
      border: 1.5px dashed var(--color-brand-line);
      border-radius: var(--radius-field);
      background: var(--color-field-focus);
    }
    dialog[open] li {
      animation: name-in var(--duration-modal) var(--ease-smooth) calc(var(--i) * 60ms) backwards;
    }
    @keyframes name-in {
      from {
        opacity: 0;
        transform: translateY(8px);
      }
    }
    .number {
      display: grid;
      flex: none;
      place-items: center;
      width: 32px;
      height: 32px;
      border-radius: 50%;
      background: var(--color-brand-soft);
      color: var(--color-accent-text);
      font-weight: 700;
    }
    dl {
      display: flex;
      flex: 1;
      flex-wrap: wrap;
      gap: var(--space-1) var(--space-6);
      min-width: 0;
      margin: 0;
    }
    dt {
      font-size: var(--text-footnote);
      color: var(--color-label);
    }
    dd {
      margin: 0;
      overflow-wrap: anywhere;
      font-weight: 700;
      letter-spacing: 0.04em;
      text-transform: uppercase;
    }
    .actions {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: var(--space-3);
      margin-block-start: var(--space-5);
    }
    @media (prefers-reduced-motion: reduce) {
      dialog[open] li {
        animation: none;
      }
    }
  `,
})
export class NameCheck {
  /** The names are right: they may be sent. */
  readonly confirmed = output();
  /** Something needs correcting. */
  readonly editing = output();

  private readonly injector = inject(Injector);
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');
  protected readonly names = signal<readonly TravellerName[]>([]);
  protected readonly closeOnBackdropClick = closeOnBackdropClick;

  open(names: readonly TravellerName[]): void {
    this.names.set(names);
    afterNextRender(
      () => {
        openSheet(this.dialog().nativeElement);
        this.heading().nativeElement.focus();
      },
      { injector: this.injector },
    );
  }

  protected edit(): void {
    this.close();
    this.editing.emit();
  }

  protected confirm(): void {
    this.close();
    this.confirmed.emit();
  }

  /** The names do not stay in the page once it is closed. */
  private close(): void {
    this.dialog().nativeElement.close();
  }
}
