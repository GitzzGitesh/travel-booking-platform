import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { RouterLink } from '@angular/router';
import { contactChannels } from '../site-footer/contact-channels';
import { closeOnBackdropClick, openSheet } from '../ui/dialog';
import { Icon } from '../ui/icon';

type Ask = 'date' | 'extras';

/**
 * "View & manage" on a booked trip: its documents, cancelling with what would come back, a date change, bags or a meal,
 * and our contact. A change is an email to our team with the booking already named: nothing about the booking changes
 * until they answer, and the dialog says so.
 */
@Component({
  selector: 'app-manage-booking',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, RouterLink],
  template: `
    <section class="card" aria-labelledby="manage-heading">
      <h2 id="manage-heading" class="titled">
        <span class="tile-icon"><app-icon name="ticket" /></span>Manage your booking
      </h2>
      <ul>
        <li>
          <a [routerLink]="['/booking', orderId(), 'itinerary']"
            ><app-icon name="download" />{{ hotel() ? 'Voucher' : 'Ticket' }} and receipt</a
          >
        </li>
        <li>
          <button type="button" (click)="cancelling.emit()">
            <app-icon name="cancel" />Cancel, see refund
          </button>
        </li>
        <li>
          <button type="button" aria-haspopup="dialog" (click)="open('date')">
            <app-icon name="calendar" />Change dates
          </button>
        </li>
        @if (!hotel()) {
          <li>
            <button type="button" aria-haspopup="dialog" (click)="open('extras')">
              <app-icon name="meal" />Add bags or a meal
            </button>
          </li>
        }
        <li>
          <button type="button" (click)="toContact()"><app-icon name="phone" />Contact us</button>
        </li>
      </ul>
    </section>

    <dialog
      #sheet
      class="modal-sheet centred"
      aria-labelledby="ask-heading"
      (click)="closeOnBackdropClick($event)"
    >
      <div class="sheet-head">
        <h2 id="ask-heading">{{ ask() === 'date' ? 'Change dates' : 'Add bags or a meal' }}</h2>
      </div>
      <div class="sheet-body">
        @if (ask() === 'date') {
          <label>
            <span class="field-label">New {{ hotel() ? 'check-in' : 'departure' }} date</span>
            <input
              class="field-input"
              type="date"
              [value]="date()"
              (input)="date.set(value($event))"
            />
          </label>
        } @else {
          <fieldset>
            <legend class="field-label">What would you like?</legend>
            @for (extra of ['Extra baggage', 'A meal', 'A seat']; track extra) {
              <label class="checkbox"
                ><input
                  type="checkbox"
                  [checked]="extras().includes(extra)"
                  (change)="toggle(extra)"
                />{{ extra }}</label
              >
            }
          </fieldset>
        }
        <label>
          <span class="field-label">Anything else we should know (optional)</span>
          <textarea
            class="field-input"
            rows="3"
            maxlength="500"
            [value]="note()"
            (input)="note.set(value($event))"
          ></textarea>
        </label>
        <p class="alert alert-info">
          This opens an email to our team. Your booking stays as it is until they answer with the
          {{ hotel() ? 'hotel’s' : 'airline’s' }} price and you agree to it.
        </p>
      </div>
      <div class="sheet-foot">
        <button type="button" class="btn btn-ghost" (click)="sheet.close()">Close</button>
        @if (ready()) {
          <a class="btn btn-primary" [href]="email()" (click)="sheet.close()">Write the email</a>
        } @else {
          <button type="button" class="btn btn-primary" disabled>Write the email</button>
        }
      </div>
    </dialog>
  `,
  styles: `
    section {
      display: grid;
      gap: var(--space-4);
      padding: var(--space-5);
    }
    ul {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(min(100%, 9.5rem), 1fr));
      gap: var(--space-3);
      margin: 0;
      padding: 0;
      list-style: none;
    }
    li > :is(a, button) {
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: var(--space-2);
      width: 100%;
      min-height: 84px;
      padding: var(--space-3);
      border: 1px solid var(--color-hairline);
      border-radius: var(--radius-control);
      background: var(--color-surface);
      color: var(--color-ink);
      font: inherit;
      font-weight: 600;
      text-align: center;
      text-decoration: none;
      cursor: pointer;
      transition: border-color var(--duration-quick) var(--ease-out);
    }
    li > :is(a, button):hover {
      border-color: var(--color-brand);
      background: #fff8f3;
    }
    li app-icon {
      color: var(--color-accent-text);
    }
    .sheet-body,
    fieldset {
      display: grid;
      gap: var(--space-4);
    }
    fieldset {
      margin: 0;
      padding: 0;
      border: 0;
    }
  `,
})
export class ManageBooking {
  private readonly document = inject(DOCUMENT);
  private readonly sheet = viewChild.required<ElementRef<HTMLDialogElement>>('sheet');
  protected readonly closeOnBackdropClick = closeOnBackdropClick;

  readonly orderId = input.required<string>();
  /** The airline's or hotel's reference, when there is one. */
  readonly reference = input<string | null>(null);
  readonly hotel = input(false);
  /** The customer wants to cancel: the page shows its cancellation part with the estimate. */
  readonly cancelling = output();

  protected readonly ask = signal<Ask>('date');
  protected readonly date = signal('');
  protected readonly extras = signal<readonly string[]>([]);
  protected readonly note = signal('');
  protected readonly ready = computed(() =>
    this.ask() === 'date' ? !!this.date() : this.extras().length > 0,
  );
  protected readonly email = computed(() => {
    const booking = this.reference() ?? this.orderId();
    const wanted =
      this.ask() === 'date'
        ? `New ${this.hotel() ? 'check-in' : 'departure'} date: ${this.date()}`
        : `I would like: ${this.extras().join(', ')}`;
    const subject = `${this.ask() === 'date' ? 'Date change' : 'Extras'} for booking ${booking}`;
    const body = [`Booking: ${booking}`, `Order: ${this.orderId()}`, wanted, this.note()]
      .filter(Boolean)
      .join('\n');
    return `mailto:${contactChannels.email}?subject=${encodeURIComponent(subject)}&body=${encodeURIComponent(body)}`;
  });

  protected open(ask: Ask): void {
    this.ask.set(ask);
    openSheet(this.sheet().nativeElement);
  }

  protected toggle(extra: string): void {
    this.extras.update((all) =>
      all.includes(extra) ? all.filter((e) => e !== extra) : [...all, extra],
    );
  }

  protected value(event: Event): string {
    return (event.target as HTMLInputElement).value;
  }

  protected toContact(): void {
    const heading = this.document.getElementById('contact-heading');
    heading?.setAttribute('tabindex', '-1');
    heading?.scrollIntoView?.({ block: 'center' });
    heading?.focus({ preventScroll: true });
  }
}
