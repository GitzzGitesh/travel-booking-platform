import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  type ElementRef,
  computed,
  effect,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import {
  Api,
  deleteSavedTraveller,
  listSavedTravellers,
  saveSavedTraveller,
  setDefaultTraveller,
  type SavedTravellerResponse,
  type SavedTravellersResponse,
  type TravellerGenderType,
} from '@travel-booking/api-client';
import { DateField } from '../shared/date-field';
import { closeOnBackdropClick, openSheet } from '../ui/dialog';
import { Icon } from '../ui/icon';
import { calendarDate } from '../flights/flight-format';
import { problemType } from '../shared/problems';

const latinName = /^[A-Za-z][A-Za-z '-]{0,59}$/;

type Field = 'givenNames' | 'surname' | 'dateOfBirth' | 'gender' | 'consent';

/**
 * Saved travellers (CUS-22): co-travellers kept on the account to fill in later bookings, each saved with the
 * customer's consent against the server's wording. Names, date of birth and gender only: never a travel document. At
 * most nine. Each add or edit dialog has its own id (made when the dialog opens and kept on retry), so a retried save
 * updates the same traveller instead of adding a second one.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DateField, Icon, ReactiveFormsModule],
  selector: 'app-saved-travellers',
  template: `
    <section class="card section" aria-labelledby="travellers-heading">
      <h2 id="travellers-heading" class="titled">
        <span class="tile-icon"><app-icon name="users" /></span>Saved travellers
      </h2>
      @if (travellers().length === 0) {
        <p class="note">
          Save the people you travel with to fill in their details faster next time. We keep only
          their name, date of birth and gender, never a passport or ID number, and only with their
          agreement. You can delete them at any time.
        </p>
      } @else {
        <ul class="list">
          @for (traveller of travellers(); track traveller.travellerId) {
            <li>
              <span class="who">
                <span class="initials" aria-hidden="true"
                  >{{ traveller.givenNames.charAt(0) }}{{ traveller.surname.charAt(0) }}</span
                >
                <strong
                  >{{ traveller.givenNames }} {{ traveller.surname }}
                  @if (traveller.isDefault) {
                    <span class="badge badge-success">Default</span>
                  }
                </strong>
                <span class="meta">Born {{ calendarDate(traveller.dateOfBirth) }}</span>
              </span>
              <span class="actions">
                @if (!traveller.isDefault) {
                  <button
                    type="button"
                    class="btn btn-ghost btn-sm"
                    [disabled]="busy()"
                    (click)="makeDefault(traveller)"
                  >
                    Set as default<span class="visually-hidden">: {{ traveller.givenNames }}</span>
                  </button>
                }
                <button type="button" class="btn btn-outline btn-sm" (click)="edit(traveller)">
                  Edit<span class="visually-hidden"> {{ traveller.givenNames }}</span>
                </button>
                <button type="button" class="btn btn-ghost btn-sm" (click)="askDelete(traveller)">
                  Delete<span class="visually-hidden"> {{ traveller.givenNames }}</span>
                </button>
              </span>
            </li>
          }
        </ul>
      }
      @if (travellers().length < max()) {
        <div class="actions">
          <button type="button" class="btn btn-primary" (click)="add()">Add a traveller</button>
        </div>
      } @else {
        <p class="note">
          You have saved {{ max() }} travellers, the most allowed. Delete one to add another.
        </p>
      }
      @if (listError(); as message) {
        <p class="alert alert-error" role="alert">{{ message }}</p>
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
    </section>

    <dialog
      #editor
      class="modal-sheet centred traveller-editor"
      aria-labelledby="traveller-editor-heading"
      (click)="closeOnBackdropClick($event)"
    >
      <form [formGroup]="form" (submit)="$event.preventDefault(); save()" novalidate>
        <div class="sheet-head">
          <h2 id="traveller-editor-heading">
            {{ editing() ? 'Edit traveller' : 'Add a traveller' }}
          </h2>
          <button type="button" class="icon-btn" (click)="editor.close()">
            <svg class="icon" viewBox="0 0 24 24" aria-hidden="true">
              <path d="M6 6l12 12M18 6 6 18" />
            </svg>
            <span class="visually-hidden">Close</span>
          </button>
        </div>
        <div class="sheet-body fields">
          <p class="note">As on their passport or ID card, in Latin letters.</p>
          <label>
            <span class="field-label">Given names</span>
            <input
              class="field-input"
              placeholder=" "
              formControlName="givenNames"
              autocomplete="off"
              maxlength="60"
              [attr.aria-invalid]="invalid('givenNames')"
            />
          </label>
          <label>
            <span class="field-label">Surname</span>
            <input
              class="field-input"
              placeholder=" "
              formControlName="surname"
              autocomplete="off"
              maxlength="60"
              [attr.aria-invalid]="invalid('surname')"
            />
          </label>
          <app-date-field
            label="Date of birth"
            formControlName="dateOfBirth"
            [invalid]="invalid('dateOfBirth')"
          />
          <fieldset class="gender">
            <legend class="field-label">Gender, as on the travel document</legend>
            <label class="checkbox choice">
              <input type="radio" formControlName="gender" value="Female" /> Female
            </label>
            <label class="checkbox choice">
              <input type="radio" formControlName="gender" value="Male" /> Male
            </label>
          </fieldset>
          <label class="checkbox wording">
            <input
              type="checkbox"
              formControlName="consent"
              [attr.aria-invalid]="invalid('consent')"
            />
            <span>{{ wording().text }}</span>
          </label>
          @if (formError(); as message) {
            <p class="alert alert-error" role="alert">{{ message }}</p>
          }
        </div>
        <div class="sheet-foot">
          <button type="button" class="btn btn-ghost" (click)="editor.close()">Cancel</button>
          <button
            type="submit"
            class="btn btn-primary"
            [attr.data-morph]="busy() ? 'busy' : null"
            [disabled]="busy()"
          >
            {{ busy() ? 'Saving…' : 'Save traveller' }}
          </button>
        </div>
      </form>
    </dialog>

    <dialog
      #remover
      class="modal-sheet centred traveller-remover"
      aria-labelledby="traveller-remover-heading"
      (click)="closeOnBackdropClick($event)"
    >
      <div class="sheet-head">
        <h2 id="traveller-remover-heading">Delete this traveller?</h2>
      </div>
      <div class="sheet-body">
        @if (deleting(); as traveller) {
          <p>
            {{ traveller.givenNames }} {{ traveller.surname }} will be removed from your account.
            Bookings already made keep their travellers.
          </p>
        }
        @if (deleteError(); as message) {
          <p class="alert alert-error" role="alert">{{ message }}</p>
        }
      </div>
      <div class="sheet-foot">
        <button type="button" class="btn btn-ghost" (click)="remover.close()">Keep</button>
        <button type="button" class="btn btn-primary" [disabled]="busy()" (click)="confirmDelete()">
          {{ busy() ? 'Deleting…' : 'Delete' }}
        </button>
      </div>
    </dialog>
  `,
  styleUrl: './account-section.css',
})
export class SavedTravellers {
  private readonly api = inject(Api);
  private readonly editor = viewChild.required<ElementRef<HTMLDialogElement>>('editor');
  private readonly remover = viewChild.required<ElementRef<HTMLDialogElement>>('remover');
  protected readonly closeOnBackdropClick = closeOnBackdropClick;
  protected readonly calendarDate = calendarDate;

  readonly initial = input.required<SavedTravellersResponse>();

  protected readonly list = signal<SavedTravellersResponse | null>(null);
  protected readonly travellers = computed(() => this.list()?.travellers ?? []);
  protected readonly max = computed(() => this.list()?.maxTravellers ?? 9);
  protected readonly wording = computed(
    () => this.list()?.consentWording ?? { version: '', text: '' },
  );

  protected readonly form = new FormGroup({
    givenNames: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.pattern(latinName)],
    }),
    surname: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.pattern(latinName)],
    }),
    dateOfBirth: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    gender: new FormControl<TravellerGenderType | null>(null, {
      validators: [Validators.required],
    }),
    consent: new FormControl(false, { nonNullable: true, validators: [Validators.requiredTrue] }),
  });

  /** The id of the traveller in the open dialog: new for each add, kept while the dialog retries. */
  protected readonly dialogId = signal<string | null>(null);
  protected readonly editing = signal(false);
  protected readonly deleting = signal<SavedTravellerResponse | null>(null);
  protected readonly busy = signal(false);
  protected readonly status = signal('');
  protected readonly formError = signal<string | null>(null);
  protected readonly deleteError = signal<string | null>(null);
  protected readonly listError = signal<string | null>(null);

  private readonly fill = effect(() => this.list.set(this.initial()));

  protected invalid(field: Field): boolean {
    const control = this.form.controls[field];
    return control.invalid && control.touched;
  }

  protected add(): void {
    this.open(crypto.randomUUID(), false);
    this.form.reset({ givenNames: '', surname: '', dateOfBirth: '', gender: null, consent: false });
  }

  protected edit(traveller: SavedTravellerResponse): void {
    this.open(traveller.travellerId, true);
    // Saving again records the consent again, so the box is asked for each time.
    this.form.reset({
      givenNames: traveller.givenNames,
      surname: traveller.surname,
      dateOfBirth: traveller.dateOfBirth,
      gender: traveller.gender,
      consent: false,
    });
  }

  protected askDelete(traveller: SavedTravellerResponse): void {
    this.deleting.set(traveller);
    this.deleteError.set(null);
    this.status.set('');
    openSheet(this.remover().nativeElement);
  }

  protected async save(): Promise<void> {
    const id = this.dialogId();
    if (!id) return;
    this.formError.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      this.formError.set(
        this.form.controls.consent.invalid
          ? 'Please confirm the traveller agrees, and check their details.'
          : 'Please check the traveller’s details.',
      );
      return;
    }
    const value = this.form.getRawValue();
    this.busy.set(true);
    try {
      const saved = await this.api.invoke(saveSavedTraveller, {
        travellerId: id,
        body: {
          givenNames: value.givenNames.trim(),
          surname: value.surname.trim(),
          dateOfBirth: value.dateOfBirth,
          gender: value.gender,
          consentWordingVersion: this.wording().version,
        },
      });
      this.list.update((list) =>
        list
          ? {
              ...list,
              travellers: list.travellers.some((t) => t.travellerId === saved.travellerId)
                ? list.travellers.map((t) => (t.travellerId === saved.travellerId ? saved : t))
                : [saved, ...list.travellers],
            }
          : list,
      );
      this.dialogId.set(null);
      this.editor().nativeElement.close();
      this.status.set(`${saved.givenNames} is saved.`);
    } catch (error) {
      await this.saveProblem(error);
    } finally {
      this.busy.set(false);
    }
  }

  /** The default traveller comes first here and in the booking form; nobody is ticked for the customer. */
  protected async makeDefault(traveller: SavedTravellerResponse): Promise<void> {
    this.busy.set(true);
    this.listError.set(null);
    this.status.set('');
    try {
      await this.api.invoke(setDefaultTraveller, { travellerId: traveller.travellerId });
      await this.refresh();
      this.status.set(`${traveller.givenNames} is your default traveller.`);
    } catch {
      this.listError.set('We could not set the default traveller. Please try again.');
    } finally {
      this.busy.set(false);
    }
  }

  protected async confirmDelete(): Promise<void> {
    const traveller = this.deleting();
    if (!traveller) return;
    this.busy.set(true);
    try {
      await this.api.invoke(deleteSavedTraveller, { travellerId: traveller.travellerId });
      this.removed(traveller);
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 404) {
        this.removed(traveller); // already gone
      } else {
        this.deleteError.set('We could not delete this traveller. Please try again.');
      }
    } finally {
      this.busy.set(false);
    }
  }

  private open(id: string, editing: boolean): void {
    this.dialogId.set(id);
    this.editing.set(editing);
    this.formError.set(null);
    this.status.set('');
    openSheet(this.editor().nativeElement);
  }

  private removed(traveller: SavedTravellerResponse): void {
    this.list.update((list) =>
      list
        ? {
            ...list,
            travellers: list.travellers.filter((t) => t.travellerId !== traveller.travellerId),
          }
        : list,
    );
    this.deleting.set(null);
    this.remover().nativeElement.close();
    this.status.set(`${traveller.givenNames} is deleted.`);
  }

  private async saveProblem(error: unknown): Promise<void> {
    const type = problemType(error);
    switch (type) {
      case 'saved-traveller-limit':
        this.formError.set(
          `You can save up to ${this.max()} travellers. Delete one to add another.`,
        );
        return;
      case 'consent-wording-outdated':
        await this.refresh();
        this.form.controls.consent.setValue(false);
        this.formError.set('The consent text has changed. Please read it and confirm again.');
        return;
      case 'saved-traveller-not-found':
        await this.refresh();
        this.formError.set('This traveller is no longer saved. Close this and add them again.');
        return;
      case 'invalid-traveller-details':
        this.formError.set(
          'Please check the names (Latin letters), the date of birth and the gender.',
        );
        return;
    }
    this.formError.set(
      error instanceof HttpErrorResponse && error.status === 429
        ? 'Too many changes in a short time. Please wait a moment and try again.'
        : 'We could not save this traveller. Please try again.',
    );
  }

  private async refresh(): Promise<void> {
    try {
      this.list.set(await this.api.invoke(listSavedTravellers));
    } catch {
      this.listError.set('We could not refresh your saved travellers.');
    }
  }
}
