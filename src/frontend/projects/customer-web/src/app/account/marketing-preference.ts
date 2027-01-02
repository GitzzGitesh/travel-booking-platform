import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import {
  Api,
  getMarketingConsent,
  setMarketingConsent,
  type MarketingConsentResponse,
} from '@travel-booking/api-client';
import { instantDate } from '../flights/flight-format';
import { Icon } from '../ui/icon';
import { problemType } from '../shared/problems';

/**
 * The email marketing preference (CUS-29, R-4): off until the customer ticks the box and saves. The box shows the
 * server's wording, and the save sends that wording's version, so the record says what the customer agreed to.
 * Service emails about bookings are always sent and have no switch.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, ReactiveFormsModule],
  selector: 'app-marketing-preference',
  template: `
    <section class="card section" aria-labelledby="marketing-heading">
      <h2 id="marketing-heading" class="titled">
        <span class="tile-icon"><app-icon name="bell" /></span>Email preferences
      </h2>
      <label class="checkbox wording">
        <input type="checkbox" checked disabled />
        <span
          ><strong>Emails about your bookings</strong><br />Confirmations, tickets, changes and
          refunds. Always sent: you need them to travel.</span
        >
      </label>
      <form class="fields" (submit)="$event.preventDefault(); save()" novalidate>
        <label class="checkbox wording">
          <input type="checkbox" [formControl]="optIn" />
          <span>{{ consent().wording.text }}</span>
        </label>
        <p class="note">
          @if (consent().email.optedIn && consent().email.changedAt) {
            You agreed to offers by email on {{ instantDate(consent().email.changedAt!) }}.
          } @else {
            You do not receive offers by email.
          }
        </p>
        @if (needsEmail()) {
          <p class="alert alert-error" role="alert">
            Add a contact email to your details first.
            <button type="button" class="btn btn-ghost btn-sm" (click)="goToEmail()">
              Add a contact email
            </button>
          </p>
        }
        @if (error(); as error) {
          <p class="alert alert-error" role="alert">{{ error }}</p>
        }
        <div class="actions">
          <button
            type="submit"
            class="btn btn-primary"
            [attr.data-morph]="busy() ? 'busy' : status() ? 'done' : null"
            [disabled]="busy()"
          >
            {{ busy() ? 'Saving…' : 'Save preferences' }}
          </button>
        </div>
        <p class="visually-hidden" role="status">{{ status() }}</p>
        @if (status()) {
          <p class="toast passing" aria-hidden="true">
            <svg class="draw-check" viewBox="0 0 24 24">
              <path d="m7 12.5 3.5 3.5L17 9" pathLength="1" />
            </svg>
            {{ status() }}
          </p>
        }
      </form>
    </section>
  `,
  styleUrl: './account-section.css',
})
export class MarketingPreference {
  private readonly api = inject(Api);
  private readonly document = inject(DOCUMENT);
  protected readonly instantDate = instantDate;

  readonly consent = input.required<MarketingConsentResponse>();
  /** Whether the profile holds a contact email (an opt-in needs one). The server checks it too. */
  readonly hasContactEmail = input(false);
  readonly saved = output<MarketingConsentResponse>();

  protected readonly optIn = new FormControl(false, { nonNullable: true });
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly needsEmail = signal(false);
  protected readonly status = signal('');

  // Unticked unless the customer has opted in: never ticked for them.
  private readonly fill = effect(() => this.optIn.setValue(this.consent().email.optedIn));

  protected async save(): Promise<void> {
    this.error.set(null);
    this.needsEmail.set(false);
    this.status.set('');
    const optIn = this.optIn.value;
    if (optIn && !this.hasContactEmail()) {
      this.needsEmail.set(true);
      return;
    }
    this.busy.set(true);
    try {
      const consent = await this.api.invoke(setMarketingConsent, {
        body: { optIn, wordingVersion: this.consent().wording.version },
      });
      this.saved.emit(consent);
      this.status.set(
        optIn ? 'You will receive offers by email.' : 'You will not receive offers by email.',
      );
    } catch (error) {
      await this.problem(error);
    } finally {
      this.busy.set(false);
    }
  }

  protected goToEmail(): void {
    this.document.getElementById('profile-email')?.focus();
  }

  private async problem(error: unknown): Promise<void> {
    const type = problemType(error);
    if (type === 'contact-email-required') {
      this.needsEmail.set(true);
      return;
    }
    if (type === 'consent-wording-outdated') {
      // The text changed since the page loaded: show the new one, unticked, and ask again.
      try {
        const fresh = await this.api.invoke(getMarketingConsent);
        this.saved.emit(fresh);
      } catch {
        // keep the message below
      }
      this.error.set('The text has changed. Please read it and save again.');
      return;
    }
    this.error.set(
      error instanceof HttpErrorResponse && error.status === 429
        ? 'Too many changes in a short time. Please wait a moment.'
        : 'We could not save your preference. Please try again shortly.',
    );
  }
}
