import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  forwardRef,
  inject,
  input,
  signal,
} from '@angular/core';
import { ControlValueAccessor, NG_VALUE_ACCESSOR } from '@angular/forms';

type Part = 'day' | 'month' | 'year';
const order: readonly Part[] = ['day', 'month', 'year'];
const lengths: Record<Part, number> = { day: 2, month: 2, year: 4 };

let nextId = 0;

/** "yyyy-MM-dd" for a date that exists (from 1900 on), otherwise "". */
export function isoDate(day: string, month: string, year: string): string {
  if (!/^\d{1,2}$/.test(day) || !/^\d{1,2}$/.test(month) || !/^\d{4}$/.test(year)) {
    return '';
  }
  const [d, m, y] = [Number(day), Number(month), Number(year)];
  const date = new Date(Date.UTC(y, m - 1, d));
  const exists = date.getUTCMonth() === m - 1 && date.getUTCDate() === d && y >= 1900;
  return exists ? `${year}-${month.padStart(2, '0')}-${day.padStart(2, '0')}` : '';
}

/** A pasted or dropped date: "17/05/1990", "17.5.1990" or "1990-05-17", as its parts. */
export function readDate(text: string): Record<Part, string> | null {
  const iso = /^\s*(\d{4})-(\d{1,2})-(\d{1,2})\s*$/.exec(text);
  const local = /^\s*(\d{1,2})[/.\- ](\d{1,2})[/.\- ](\d{4})\s*$/.exec(text);
  const [day, month, year] = iso ? [iso[3], iso[2], iso[1]] : local ? local.slice(1) : [];
  return day ? { day: day.padStart(2, '0'), month: month.padStart(2, '0'), year } : null;
}

/**
 * A date typed as DD / MM / YYYY in three parts, with no calendar: each part moves on once it is complete, and Backspace
 * in an empty one goes back. The form control's value is "yyyy-MM-dd", or "" until the three parts make a real date, so
 * the form's own `required` rule covers an unfinished one. Dates read day first, as everywhere on the site.
 */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  selector: 'app-date-field',
  providers: [
    { provide: NG_VALUE_ACCESSOR, useExisting: forwardRef(() => DateField), multi: true },
  ],
  template: `
    <span class="field-label" [id]="id + '-label'">{{ label() }}</span>
    <div
      class="parts"
      role="group"
      [attr.aria-labelledby]="id + '-label'"
      [class.wrong]="invalid() || impossible()"
      (focusout)="leave($event)"
      (paste)="paste($event)"
    >
      @for (part of order; track part; let last = $last) {
        <input
          type="text"
          inputmode="numeric"
          autocomplete="off"
          [class]="part"
          [attr.data-part]="part"
          [attr.aria-label]="names[part]"
          [placeholder]="placeholders[part]"
          [attr.maxlength]="lengths[part]"
          [value]="values()[part]"
          [disabled]="disabled()"
          [attr.aria-invalid]="invalid() || impossible()"
          [attr.aria-describedby]="impossible() ? id + '-error' : describedBy() || null"
          (input)="type(part, $event)"
          (keydown)="key(part, $event)"
          (focus)="$any($event.target).select()"
        />
        @if (!last) {
          <span class="slash" aria-hidden="true">/</span>
        }
      }
    </div>
    @if (impossible()) {
      <span class="field-error" [id]="id + '-error'">Check this date: it does not exist.</span>
    }
  `,
  styles: `
    :host {
      position: relative;
      display: grid;
      align-content: start;
      gap: var(--space-1);
    }
    /* The label sits inside the field, at its top, as for every field (production.css). */
    .field-label {
      position: absolute;
      inset-block-start: 8px;
      inset-inline-start: 14px;
      z-index: 1;
      pointer-events: none;
    }
    .parts {
      display: flex;
      align-items: center;
      min-height: 52px;
      padding: 20px 14px 4px;
      border: 1px solid var(--color-line-strong);
      border-radius: var(--radius-control);
      background: var(--color-surface);
      transition: border-color var(--duration-quick) var(--ease-out);
    }
    .parts:focus-within {
      border-color: var(--color-brand);
      box-shadow: var(--shadow-field-focus);
    }
    .parts.wrong {
      border-color: var(--color-danger);
      animation: date-shake var(--duration-shake) var(--ease-in-out);
    }
    input {
      width: 2.5ch;
      min-width: 2.1rem;
      min-height: 44px;
      padding: 0;
      border: 0;
      border-radius: var(--radius-xs);
      outline: 2px solid transparent;
      background: transparent;
      color: var(--color-ink);
      font: inherit;
      font-variant-numeric: tabular-nums;
      text-align: center;
      caret-color: var(--color-brand);
    }
    /* The part being typed: a soft orange pill, as the border is the whole field's. */
    input:focus {
      background: linear-gradient(var(--color-brand-soft) 0 0) center / 100% 28px no-repeat;
    }
    input.year {
      min-width: 3.5rem;
    }
    input::placeholder {
      color: var(--color-muted);
      opacity: 1;
    }
    .slash {
      padding-inline: 2px;
      color: var(--color-muted);
    }
    @keyframes date-shake {
      20%,
      60% {
        transform: translateX(-5px);
      }
      40%,
      80% {
        transform: translateX(5px);
      }
    }
  `,
})
export class DateField implements ControlValueAccessor {
  readonly label = input.required<string>();
  readonly describedBy = input('');
  readonly invalid = input(false);

  protected readonly id = `date-${nextId++}`;
  protected readonly order = order;
  protected readonly lengths = lengths;
  protected readonly names: Record<Part, string> = { day: 'Day', month: 'Month', year: 'Year' };
  protected readonly placeholders: Record<Part, string> = { day: 'DD', month: 'MM', year: 'YYYY' };
  protected readonly values = signal<Record<Part, string>>({ day: '', month: '', year: '' });
  protected readonly disabled = signal(false);
  /** Three complete parts that are no date, such as 31/02/1990. */
  protected readonly impossible = computed(() => {
    const { day, month, year } = this.values();
    return !!day && !!month && year.length === 4 && !isoDate(day, month, year);
  });

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private onChange: (value: string) => void = () => undefined;
  private onTouched: () => void = () => undefined;

  writeValue(value: string | null | undefined): void {
    this.values.set(readDate(value ?? '') ?? { day: '', month: '', year: '' });
  }

  registerOnChange(fn: (value: string) => void): void {
    this.onChange = fn;
  }

  registerOnTouched(fn: () => void): void {
    this.onTouched = fn;
  }

  setDisabledState(disabled: boolean): void {
    this.disabled.set(disabled);
  }

  protected type(part: Part, event: Event): void {
    const box = event.target as HTMLInputElement;
    let digits = box.value.replace(/\D/g, '').slice(0, lengths[part]);
    const deleting = ((event as InputEvent).inputType ?? '').startsWith('delete');
    // A first digit no day or month starts with is the whole number: 5 is 05.
    if (!deleting && digits.length === 1 && Number(digits) > (part === 'day' ? 3 : 1)) {
      digits = part === 'year' ? digits : `0${digits}`;
    }
    this.put(part, digits);
    box.value = digits; // also when the value is the same but the box held something else
    if (!deleting && digits.length === lengths[part]) {
      this.move(part, 1);
    }
  }

  protected key(part: Part, event: KeyboardEvent): void {
    const box = event.target as HTMLInputElement;
    const atStart = box.selectionStart === 0 && box.selectionEnd === 0;
    const atEnd = box.selectionStart === box.value.length;
    if (event.key === 'Backspace' && !box.value) {
      event.preventDefault();
      this.move(part, -1);
    } else if (/^[/.\- ]$/.test(event.key)) {
      event.preventDefault();
      if (box.value) {
        this.move(part, 1);
      }
    } else if (event.key === 'ArrowLeft' && atStart) {
      this.move(part, -1);
    } else if (event.key === 'ArrowRight' && atEnd) {
      this.move(part, 1);
    }
  }

  protected paste(event: ClipboardEvent): void {
    const date = readDate(event.clipboardData?.getData('text') ?? '');
    if (date) {
      event.preventDefault();
      this.values.set(date);
      this.emit();
      this.box('year')?.focus();
    }
  }

  protected leave(event: FocusEvent): void {
    const part = (event.target as HTMLElement).dataset['part'] as Part | undefined;
    const value = part ? this.values()[part] : '';
    if (part && part !== 'year' && value.length === 1) {
      this.put(part, value.padStart(2, '0'));
    }
    if (!this.host.contains(event.relatedTarget as Node | null)) {
      this.onTouched();
    }
  }

  private put(part: Part, value: string): void {
    this.values.update((values) => ({ ...values, [part]: value }));
    this.emit();
  }

  private emit(): void {
    const { day, month, year } = this.values();
    this.onChange(isoDate(day, month, year));
  }

  private box(part: Part): HTMLInputElement | null {
    return this.host.querySelector(`input[data-part="${part}"]`);
  }

  private move(from: Part, by: 1 | -1): void {
    const to = order[order.indexOf(from) + by];
    if (to) {
      this.box(to)?.focus();
    }
  }
}
