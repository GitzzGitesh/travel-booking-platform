import { ChangeDetectionStrategy, Component, forwardRef, input, signal } from '@angular/core';
import { ControlValueAccessor, NG_VALUE_ACCESSOR } from '@angular/forms';
import { countries, homeCountry, joinPhone, splitPhone } from './countries';

let nextId = 0;

/**
 * A phone number as a country code and a national number (CUS-09): Tunisia (+216) is preselected, and the value is one
 * E.164 string (`+21620123456`), so the server contract stays a single phone field. A value that is not E.164 (an old
 * entry) is shown as typed, with the home country selected; the form's E.164 rule then asks for it again. Use it with
 * a form control; validate it with `Validators.pattern(e164Pattern)`.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  selector: 'app-phone-field',
  providers: [
    { provide: NG_VALUE_ACCESSOR, useExisting: forwardRef(() => PhoneField), multi: true },
  ],
  template: `
    <span class="field-label" [id]="id + '-label'">{{ label() }}</span>
    <div class="phone" role="group" [attr.aria-labelledby]="id + '-label'">
      <select
        class="field-select code"
        [id]="id + '-country'"
        aria-label="Country code"
        autocomplete="tel-country-code"
        [disabled]="disabled()"
        [value]="country()"
        (change)="setCountry($any($event.target).value)"
        (blur)="touched()"
      >
        @for (option of countries; track option.code) {
          <option [value]="option.code" [selected]="option.code === country()">
            {{ option.name }} (+{{ option.dial }})
          </option>
        }
      </select>
      <input
        class="field-input"
        type="tel"
        inputmode="tel"
        autocomplete="tel-national"
        maxlength="20"
        [id]="inputId() || id + '-number'"
        [attr.aria-labelledby]="id + '-label'"
        [attr.aria-describedby]="describedBy() || null"
        [attr.aria-invalid]="invalid()"
        [disabled]="disabled()"
        [value]="national()"
        (input)="setNational($any($event.target).value)"
        (blur)="touched()"
      />
    </div>
  `,
  styles: `
    :host {
      display: block;
    }
    .phone {
      display: grid;
      grid-template-columns: minmax(0, 11rem) minmax(0, 1fr);
      gap: var(--space-2);
      margin-block-start: var(--space-1);
    }
    /* Narrow phones (CUS-09): the country code wraps above the number, so neither is cut. */
    @media (max-width: 399.98px) {
      .phone {
        grid-template-columns: minmax(0, 1fr);
      }
    }
  `,
})
export class PhoneField implements ControlValueAccessor {
  readonly label = input('Mobile phone');
  /** The number input's id, for a `<label for>` or an error message link. */
  readonly inputId = input('');
  readonly describedBy = input('');
  readonly invalid = input(false);

  protected readonly id = `phone-${nextId++}`;
  protected readonly countries = countries;
  protected readonly country = signal(homeCountry);
  protected readonly national = signal('');
  protected readonly disabled = signal(false);

  private onChange: (value: string | null) => void = () => undefined;
  private onTouched: () => void = () => undefined;

  writeValue(value: string | null | undefined): void {
    const split = splitPhone(value, this.country());
    if (split) {
      this.country.set(split.country);
      this.national.set(split.national);
    } else {
      this.national.set(value ?? '');
    }
  }

  registerOnChange(fn: (value: string | null) => void): void {
    this.onChange = fn;
  }

  registerOnTouched(fn: () => void): void {
    this.onTouched = fn;
  }

  setDisabledState(disabled: boolean): void {
    this.disabled.set(disabled);
  }

  protected setCountry(code: string): void {
    this.country.set(code);
    this.emit();
  }

  protected setNational(value: string): void {
    this.national.set(value);
    this.emit();
  }

  protected touched(): void {
    this.onTouched();
  }

  private emit(): void {
    this.onChange(joinPhone(this.country(), this.national()));
  }
}
