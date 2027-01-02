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
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import {
  Api,
  eraseCustomerProfile,
  saveCustomerProfile,
  type HttpValidationProblemDetails,
  type ProfileResponse,
} from '@travel-booking/api-client';
import { e164Pattern } from '../shared/countries';
import { PhoneField } from '../shared/phone-field';
import { Icon } from '../ui/icon';
import { problemBody } from '../shared/problems';

const fieldNames = ['displayName', 'contactEmail', 'contactPhone'] as const;
type Field = (typeof fieldNames)[number];

/**
 * The customer's contact details (CUS-21): a display name, and a contact email and phone that later fill in bookings.
 * Every field is optional; clearing all of them, or "Remove my details", erases the profile.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, ReactiveFormsModule, PhoneField],
  selector: 'app-profile-form',
  template: `
    <section class="card section" aria-labelledby="profile-heading">
      <div class="head pinned">
        <h2 id="profile-heading" class="titled">
          <span class="tile-icon"><app-icon name="user" /></span>Your details
        </h2>
        <button
          type="submit"
          form="profile-form"
          class="btn btn-primary"
          [attr.data-morph]="busy() ? 'busy' : status() ? 'done' : null"
          [disabled]="busy()"
        >
          {{ busy() ? 'Saving…' : 'Save details' }}
        </button>
      </div>
      <p class="tip">
        <span class="tile-icon"><app-icon name="ticket" /></span>
        We use these to greet you and to fill in your next booking. All are optional.
      </p>
      <form
        id="profile-form"
        class="fields two"
        [formGroup]="form"
        (submit)="$event.preventDefault(); save()"
        novalidate
      >
        <label>
          <span class="field-label">Name to greet you by</span>
          <input
            id="profile-name"
            class="field-input"
            placeholder=" "
            formControlName="displayName"
            autocomplete="nickname"
            maxlength="60"
            [attr.aria-invalid]="invalid('displayName')"
            [attr.aria-describedby]="invalid('displayName') ? 'profile-name-error' : null"
          />
          @if (invalid('displayName')) {
            <span id="profile-name-error" class="field-error">Use up to 60 characters.</span>
          }
        </label>
        <label>
          <span class="field-label">Contact email</span>
          <input
            id="profile-email"
            class="field-input"
            placeholder=" "
            type="email"
            formControlName="contactEmail"
            autocomplete="email"
            maxlength="254"
            [attr.aria-invalid]="invalid('contactEmail')"
            [attr.aria-describedby]="invalid('contactEmail') ? 'profile-email-error' : null"
          />
          @if (invalid('contactEmail')) {
            <span id="profile-email-error" class="field-error"
              >Enter an email address such as name@example.com.</span
            >
          }
        </label>
        <div>
          <app-phone-field
            formControlName="contactPhone"
            label="Mobile phone"
            inputId="profile-phone"
            [invalid]="invalid('contactPhone')"
            [describedBy]="invalid('contactPhone') ? 'profile-phone-error' : ''"
          />
          @if (invalid('contactPhone')) {
            <span id="profile-phone-error" class="field-error"
              >Enter the mobile number without the country code, such as 20 123 456.</span
            >
          }
        </div>
        @if (error(); as error) {
          <p class="alert alert-error" role="alert">{{ error }}</p>
        }
        @if (hasDetails()) {
          <div class="actions">
            @if (confirmingErase()) {
              <span class="confirm">
                Remove your saved details?
                <button
                  type="button"
                  class="btn btn-outline btn-sm"
                  [disabled]="busy()"
                  (click)="erase()"
                >
                  Remove
                </button>
                <button
                  type="button"
                  class="btn btn-ghost btn-sm"
                  (click)="confirmingErase.set(false)"
                >
                  Keep
                </button>
              </span>
            } @else {
              <button type="button" class="btn btn-ghost" (click)="confirmingErase.set(true)">
                Remove my details
              </button>
            }
          </div>
        }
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
export class ProfileForm {
  private readonly api = inject(Api);

  readonly profile = input.required<ProfileResponse>();
  readonly saved = output<ProfileResponse>();

  protected readonly form = new FormGroup({
    displayName: new FormControl('', {
      nonNullable: true,
      validators: [Validators.maxLength(60)], // trimmed when saved
    }),
    contactEmail: new FormControl('', {
      nonNullable: true,
      validators: [Validators.email, Validators.maxLength(254)],
    }),
    contactPhone: new FormControl<string | null>(null, {
      validators: [Validators.pattern(e164Pattern)],
    }),
  });
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly status = signal('');
  protected readonly confirmingErase = signal(false);
  protected readonly hasDetails = signal(false);

  private readonly fill = effect(() => {
    const profile = this.profile();
    this.form.reset({
      displayName: profile.displayName ?? '',
      contactEmail: profile.contactEmail ?? '',
      contactPhone: profile.contactPhone ?? null,
    });
    this.hasDetails.set(!!(profile.displayName || profile.contactEmail || profile.contactPhone));
  });

  protected invalid(field: Field): boolean {
    const control = this.form.controls[field];
    return control.invalid && (control.touched || control.dirty);
  }

  protected async save(): Promise<void> {
    this.status.set('');
    this.error.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const value = this.form.getRawValue();
    await this.run(
      () =>
        this.api.invoke(saveCustomerProfile, {
          body: {
            displayName: value.displayName.trim() || null,
            contactEmail: value.contactEmail.trim() || null,
            contactPhone: value.contactPhone || null,
          },
        }),
      'Your details are saved.',
    );
  }

  protected async erase(): Promise<void> {
    this.status.set('');
    this.error.set(null);
    await this.run(async () => {
      await this.api.invoke(eraseCustomerProfile);
      return {
        displayName: null,
        contactEmail: null,
        contactPhone: null,
        updatedAt: null,
      } as ProfileResponse;
    }, 'Your details are removed.');
    this.confirmingErase.set(false);
  }

  private async run(call: () => Promise<ProfileResponse>, done: string): Promise<void> {
    this.busy.set(true);
    try {
      const profile = await call();
      this.saved.emit(profile);
      this.status.set(done);
    } catch (error) {
      this.error.set(this.problem(error));
    } finally {
      this.busy.set(false);
    }
  }

  // The server names the field that failed, never the value given.
  private problem(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 400) {
        const errors = problemBody<HttpValidationProblemDetails>(error)?.errors ?? {};
        for (const field of fieldNames) {
          if (Object.keys(errors).some((key) => key.toLowerCase() === field.toLowerCase())) {
            this.form.controls[field].setErrors({ server: true });
            this.form.controls[field].markAsTouched();
          }
        }
        return 'Please check the highlighted details.';
      }
      if (error.status === 409)
        return 'Your details were changed at the same time. Please try again.';
      if (error.status === 429) return 'Too many changes in a short time. Please wait a moment.';
    }
    return 'We could not save your details. Please try again shortly.';
  }
}
