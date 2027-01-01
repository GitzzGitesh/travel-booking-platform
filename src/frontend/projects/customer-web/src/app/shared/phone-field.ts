import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  ElementRef,
  computed,
  forwardRef,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { ControlValueAccessor, NG_VALUE_ACCESSOR } from '@angular/forms';
import { closeOnBackdropClick, openSheet } from '../ui/dialog';
import { countries, homeCountry, joinPhone, splitPhone } from './countries';

let nextId = 0;

/** A country's flag as its two regional letters: an emoji flag, or plain letters where the system draws none (Windows). */
function flagOf(code: string): string {
  return String.fromCodePoint(...[...code].map((letter) => 0x1f1a5 + letter.charCodeAt(0)));
}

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
      <button
        #code
        type="button"
        class="field-input code"
        [id]="id + '-country'"
        aria-haspopup="dialog"
        [disabled]="disabled()"
        (click)="choose()"
      >
        <!-- Its name is its own text, so what is seen is also what is said (WCAG 2.5.3). -->
        <span class="visually-hidden">Country code: {{ selected().name }}</span>
        <span class="flag" aria-hidden="true">{{ flagOf(country()) }}</span>
        <span class="dial">+{{ selected().dial }}</span>
        <svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
      </button>
      <input
        #number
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

    <!-- The countries, with a search: a popover by the field, a bottom sheet on phones. -->
    <dialog
      #sheet
      class="modal-sheet countries"
      [attr.aria-labelledby]="id + '-countries'"
      (click)="closeOnBackdropClick($event)"
      (close)="open.set(false)"
    >
      @if (open()) {
        <div class="sheet-head">
          <h2 [id]="id + '-countries'">Country code</h2>
          <button type="button" class="icon-btn" aria-label="Close" (click)="sheet.close()">
            <svg class="icon" viewBox="0 0 24 24" aria-hidden="true">
              <path d="M18 6 6 18M6 6l12 12" />
            </svg>
          </button>
        </div>
        <div class="find">
          <input
            class="field-input"
            type="text"
            autofocus
            aria-label="Search for a country"
            placeholder="Search for a country"
            autocomplete="off"
            [value]="sought()"
            (input)="sought.set($any($event.target).value)"
            (keydown.enter)="$event.preventDefault(); $event.stopPropagation(); pickFirst()"
          />
        </div>
        <ul class="list">
          @for (option of found(); track option.code) {
            <li>
              <button
                type="button"
                [attr.aria-current]="option.code === country() ? 'true' : null"
                (click)="setCountry(option.code)"
              >
                <span class="flag" aria-hidden="true">{{ flagOf(option.code) }}</span>
                <span class="name">{{ option.name }}</span>
                <span class="dial">+{{ option.dial }}</span>
              </button>
            </li>
          } @empty {
            <li class="none"><span role="status">No country matches.</span></li>
          }
        </ul>
      }
    </dialog>
  `,
  styles: `
    :host {
      position: relative;
      display: block;
    }
    /* One field: its label inside at the top, then the country code and the number side by side. */
    :host > .field-label {
      position: absolute;
      inset-block-start: 8px;
      inset-inline-start: 14px;
      z-index: 1;
      pointer-events: none;
    }
    .phone {
      display: grid;
      grid-template-columns: auto minmax(0, 1fr);
      min-height: 52px;
      padding: 20px 4px 2px 8px;
      border: 1px solid var(--color-line-strong);
      border-radius: 12px;
      background: var(--color-surface);
      transition: border-color var(--duration-quick) var(--ease-out);
    }
    .phone:hover {
      border-color: var(--color-ink-2);
    }
    .phone:focus-within {
      border-color: var(--color-brand);
      box-shadow: var(--shadow-field-focus);
    }
    .phone:has([aria-invalid='true']) {
      border-color: var(--color-danger);
    }
    .phone > .field-input,
    .phone > .field-input:focus {
      min-height: 28px;
      padding: 0 6px;
      border: 0;
      border-radius: 6px;
      background: none;
      box-shadow: none;
    }
    .phone > .code {
      display: flex;
      align-items: center;
      gap: 6px;
      width: auto;
      cursor: pointer;
    }
    .phone > .code:hover {
      background: #fff4ec;
    }
    .phone > .code:focus-visible {
      outline: 2px solid var(--color-focus);
    }
    .code .icon {
      width: 1rem;
      height: 1rem;
      color: var(--color-muted);
      transition: transform var(--duration-base) var(--ease-smooth);
    }
    .phone:has(+ dialog[open]) .code .icon {
      transform: rotate(180deg);
    }
    .flag {
      font-size: 1.1em;
      line-height: 1;
    }
    .dial {
      font-variant-numeric: tabular-nums;
      white-space: nowrap;
    }
    .find {
      padding: var(--space-3) var(--space-4);
    }
    .list {
      height: min(18rem, 50dvh);
      margin: 0;
      padding: 0 var(--space-2) var(--space-2);
      overflow-y: auto;
      overscroll-behavior: contain;
      list-style: none;
    }
    .list button {
      display: flex;
      align-items: center;
      gap: var(--space-3);
      width: 100%;
      min-height: 44px;
      padding: var(--space-1) var(--space-3);
      border: 0;
      border-radius: var(--radius-control);
      background: none;
      color: var(--color-ink);
      text-align: start;
      cursor: pointer;
    }
    .list button:hover {
      background: var(--color-fill);
    }
    .list button[aria-current] {
      background: var(--color-brand-soft);
      color: var(--color-accent-text);
      font-weight: 700;
    }
    .list .name {
      flex: 1;
      min-width: 0;
    }
    .list .dial,
    .none {
      color: var(--color-muted);
    }
    .none {
      padding: var(--space-3);
    }
    @media (min-width: 640px) {
      .countries {
        width: 22rem;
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
  protected readonly country = signal(homeCountry);
  protected readonly national = signal('');
  protected readonly disabled = signal(false);
  protected readonly flagOf = flagOf;
  protected readonly closeOnBackdropClick = closeOnBackdropClick;
  protected readonly selected = computed(
    () => countries.find((c) => c.code === this.country()) ?? countries[0],
  );
  /** The country list is drawn only while it is open, filtered by name, code or dialling code. */
  protected readonly open = signal(false);
  protected readonly sought = signal('');
  protected readonly found = computed(() => {
    const sought = this.sought().trim().toLowerCase().replace(/^\+/, '');
    return countries.filter(
      (c) =>
        c.name.toLowerCase().includes(sought) ||
        c.code.toLowerCase() === sought ||
        c.dial.startsWith(sought),
    );
  });
  private readonly sheet = viewChild.required<ElementRef<HTMLDialogElement>>('sheet');
  private readonly code = viewChild.required<ElementRef<HTMLElement>>('code');
  private readonly number = viewChild.required<ElementRef<HTMLInputElement>>('number');
  private readonly changes = inject(ChangeDetectorRef);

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

  protected choose(): void {
    this.sought.set('');
    this.open.set(true);
    this.changes.detectChanges(); // the list is in the dialog before it is measured and shown
    openSheet(this.sheet().nativeElement, this.code().nativeElement);
  }

  protected pickFirst(): void {
    const first = this.found()[0];
    if (first) {
      this.setCountry(first.code);
    }
  }

  protected setCountry(code: string): void {
    this.country.set(code);
    this.sheet().nativeElement.close();
    this.number().nativeElement.focus(); // next, the number itself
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
