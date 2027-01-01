import { isPlatformBrowser, NgTemplateOutlet } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  PLATFORM_ID,
  afterRenderEffect,
  computed,
  forwardRef,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { type ControlValueAccessor, NG_VALUE_ACCESSOR } from '@angular/forms';
import type { AirportResponse } from '@travel-booking/api-client';
import { type Subscription, Subject, catchError, debounceTime, map, of, switchMap } from 'rxjs';
import { displayLocale } from '../../display-locale';
import { KeepTyped } from '../../ui/keep-typed';
import { AirportLookup } from './airport-lookup';

/** Mirrors the lookup's rules (AirportLookupRequest): letters, marks, spaces, apostrophes, dots and hyphens. */
const lookupText = /^[\p{L}\p{M} '’.-]+$/u;
const airportCode = /^[A-Za-z]{3}$/;
const minQuery = 2;
export const lookupDebounceMs = 200;

export const lookupUnavailable = 'Suggestions are unavailable. Enter a three-letter airport code.';

let regionNames: Intl.DisplayNames | null | undefined;

/** "TN" → "Tunisia", in the display locale; the code itself where the runtime cannot name it. */
export function countryName(countryCode: string): string {
  if (regionNames === undefined) {
    try {
      regionNames = new Intl.DisplayNames([displayLocale], { type: 'region' });
    } catch {
      regionNames = null;
    }
  }
  try {
    return regionNames?.of(countryCode) ?? countryCode;
  } catch {
    return countryCode;
  }
}

/** "Tunis-Carthage International Airport, Tunis, Tunisia (TUN)": how an option is read out. */
export function airportLabel(airport: AirportResponse): string {
  return `${airport.name}, ${airport.cityName}, ${countryName(airport.countryCode)} (${airport.code})`;
}

/** What the form holds for typed text: exactly three letters are a code (upper-cased); anything else stays as typed. */
function manualValue(text: string): string {
  const trimmed = text.trim();
  return airportCode.test(trimmed) ? trimmed.toUpperCase() : trimmed;
}

type LookupResult =
  | { readonly kind: 'none' }
  | {
      readonly kind: 'airports';
      readonly query: string;
      readonly airports: readonly AirportResponse[];
    }
  | { readonly kind: 'error' };

interface Section {
  readonly key: string;
  /** The city heading, for a city with two or more airports in the list; null for a single airport. */
  readonly city: string | null;
  readonly headingId: string;
  readonly items: readonly { readonly airport: AirportResponse; readonly index: number }[];
}

/**
 * The airport field (design-system.md, "Airport field is an ARIA combobox"): an ARIA 1.2 combobox with a list of
 * suggestions from our airport lookup. The form control's value is always what the search sends: the chosen airport's
 * code, three typed letters as a code, or other typed text as it is (so the page's code validator flags it). The
 * suggestions only help: when the lookup is slow, rate-limited or down, typing a code still searches (F-90).
 *
 * It renders the input and its list inside the page's field (tile); the page keeps the label, the hint line (which shows
 * `airport()`'s name once known) and the error message. SSR-safe: nothing is fetched during the server render.
 */
@Component({
  selector: 'app-airport-combobox',
  exportAs: 'airportCombobox',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [NgTemplateOutlet, KeepTyped],
  templateUrl: './airport-combobox.html',
  styleUrl: './airport-combobox.css',
  providers: [
    { provide: NG_VALUE_ACCESSOR, useExisting: forwardRef(() => AirportCombobox), multi: true },
  ],
})
export class AirportCombobox implements ControlValueAccessor {
  private readonly lookup = inject(AirportLookup);
  private readonly browser = isPlatformBrowser(inject(PLATFORM_ID));
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  readonly inputId = input.required<string>();
  /** The field's visible label ("From"), naming its list of suggestions. */
  readonly label = input.required<string>();
  readonly describedBy = input<string | null>(null);
  readonly invalid = input(false);
  readonly placeholder = input('Add airport');
  /** Which edge of the field the list lines up with: the route's first field opens from its start, the last from its end. */
  readonly align = input<'start' | 'end'>('start');

  private readonly field = viewChild.required<ElementRef<HTMLInputElement>>('field');

  /** The airport the value names, once known: a chosen option, or a code we have looked up. */
  readonly airport = signal<AirportResponse | null>(null);
  /** True while the customer types, until the text is committed (an option, Enter, leaving the field). */
  readonly editing = signal(false);

  protected readonly text = signal('');
  protected readonly options = signal<readonly AirportResponse[]>([]);
  /** Whether the list of suggestions is open (the page fills its tile while it is). */
  readonly expanded = signal(false);
  protected readonly active = signal(-1);
  protected readonly announcement = signal('');
  protected readonly disabled = signal(false);

  protected readonly listId = computed(() => `${this.inputId()}-listbox`);
  protected readonly activeId = computed(() =>
    this.expanded() && this.active() >= 0 ? this.optionId(this.active()) : null,
  );

  /** Consecutive airports of one city sit under its heading; any other airport stands alone. */
  protected readonly sections = computed<readonly Section[]>(() => {
    const list = this.options();
    const sections: Section[] = [];
    for (let start = 0; start < list.length;) {
      let end = start + 1;
      while (end < list.length && sameCity(list[end], list[start])) end++;
      const items = list.slice(start, end).map((airport, k) => ({ airport, index: start + k }));
      sections.push({
        key: `${start}-${list[start].code}`,
        city: items.length > 1 ? list[start].cityName : null,
        headingId: `${this.inputId()}-group-${start}`,
        items,
      });
      start = end;
    }
    return sections;
  });

  protected readonly airportLabel = airportLabel;
  protected readonly countryName = countryName;

  private readonly queries = new Subject<string | null>();
  private readonly cache = new Map<string, readonly AirportResponse[]>();
  private resolving: Subscription | null = null;
  private focused = false;
  private onChange: (value: string) => void = () => undefined;
  private onTouched: () => void = () => undefined;

  constructor() {
    this.queries
      .pipe(
        debounceTime(lookupDebounceMs),
        switchMap((query) => this.fetch(query)),
        takeUntilDestroyed(),
      )
      .subscribe((result) => this.apply(result));
    // The active option is scrolled into view once it is rendered: opening with ArrowUp shows the list and moves to its
    // last option in one step, and a hidden list cannot scroll. Browser only (render effects never run on the server).
    afterRenderEffect(() => {
      const id = this.activeId();
      if (!id) return;
      this.host.nativeElement
        .querySelector<HTMLElement>(`#${id}`)
        ?.scrollIntoView?.({ block: 'nearest' });
    });
  }

  writeValue(value: string | null): void {
    const raw = (value ?? '').trim();
    const code = airportCode.test(raw) ? raw.toUpperCase() : null;
    this.text.set(code ?? raw);
    this.editing.set(false);
    this.close();
    this.options.set([]);
    this.queries.next(null);
    this.airport.set(code ? (this.lookup.known(code) ?? null) : null);
    if (code && !this.airport()) {
      this.resolve(code);
    }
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

  protected optionId(index: number): string {
    return `${this.inputId()}-option-${index}`;
  }

  protected onFocus(): void {
    this.focused = true;
  }

  protected onInput(event: Event): void {
    const raw = (event.target as HTMLInputElement).value;
    this.text.set(raw);
    this.editing.set(true);
    this.airport.set(null);
    this.active.set(-1);
    this.onChange(manualValue(raw));
    const query = raw.trim();
    if (query.length >= minQuery && lookupText.test(query)) {
      this.queries.next(query);
    } else {
      this.queries.next(null);
      this.close();
      this.options.set([]);
    }
  }

  protected onBlur(): void {
    this.focused = false;
    this.close();
    this.commitTyped();
    this.onTouched();
  }

  protected onKeydown(event: KeyboardEvent): void {
    switch (event.key) {
      case 'ArrowDown':
        event.preventDefault();
        if (event.altKey) {
          this.open();
        } else if (!this.expanded()) {
          if (this.open()) this.moveTo(0);
        } else {
          this.move(1);
        }
        return;
      case 'ArrowUp':
        event.preventDefault();
        if (!this.expanded()) {
          if (this.open()) this.moveTo(this.options().length - 1);
        } else {
          this.move(-1);
        }
        return;
      case 'Enter':
        if (this.expanded() && this.active() >= 0) {
          // Choosing an option never submits the search.
          event.preventDefault();
          this.choose(this.active());
        } else {
          // The typed text is committed, and the form's own Enter submits the search.
          this.close();
          this.commitTyped();
        }
        return;
      case 'Escape':
        if (this.expanded()) {
          event.preventDefault();
          this.close();
        } else if (this.text()) {
          event.preventDefault();
          this.clear();
        }
        return;
      case 'Tab':
        this.close();
        return;
    }
  }

  protected choose(index: number): void {
    const airport = this.options()[index];
    if (!airport) return;
    this.text.set(airport.code);
    this.airport.set(airport);
    this.editing.set(false);
    this.close();
    this.onChange(airport.code);
    // A pointer choice: the list's mousedown kept focus in the field, which stays there.
    if (this.browser && document.activeElement !== this.field().nativeElement) {
      this.field().nativeElement.focus();
    }
  }

  private open(): boolean {
    if (!this.options().length) return false;
    this.expanded.set(true);
    return true;
  }

  private close(): void {
    this.expanded.set(false);
    this.active.set(-1);
  }

  private clear(): void {
    this.text.set('');
    this.airport.set(null);
    this.editing.set(false);
    this.options.set([]);
    this.queries.next(null);
    this.onChange('');
  }

  private move(step: number): void {
    const count = this.options().length;
    const active = this.active();
    // From no active option, Down goes to the first and Up to the last; otherwise both wrap.
    this.moveTo(active < 0 ? (step > 0 ? 0 : count - 1) : (active + step + count) % count);
  }

  private moveTo(index: number): void {
    this.active.set(index);
  }

  /** Text left in the field becomes its value: three letters as an upper-case code, anything else as typed. */
  private commitTyped(): void {
    if (!this.editing()) return;
    this.editing.set(false);
    // A lookup still waiting for its debounce is dropped: the field is no longer being typed in.
    this.queries.next(null);
    const value = manualValue(this.text());
    if (airportCode.test(value)) {
      this.text.set(value);
      const known =
        this.options().find((airport) => airport.code === value) ?? this.lookup.known(value);
      this.airport.set(known ?? null);
      if (!known) this.resolve(value);
    }
    this.onChange(value);
  }

  /** A code set without a choice (a link, the swap, a typed code): its airport's name, looked up once, browser only. */
  private resolve(code: string): void {
    this.resolving?.unsubscribe();
    if (!this.browser) return;
    this.resolving = this.lookup.search(code, 1).subscribe({
      next: ([first]) => {
        if (first?.code === code && this.text().toUpperCase() === code && !this.editing()) {
          this.airport.set(first);
        }
      },
      error: () => undefined,
    });
  }

  private fetch(query: string | null) {
    if (!query || !this.browser) return of<LookupResult>({ kind: 'none' });
    const key = query.toLocaleLowerCase(displayLocale);
    const cached = this.cache.get(key);
    if (cached) return of<LookupResult>({ kind: 'airports', query, airports: cached });
    return this.lookup.search(query).pipe(
      map((airports): LookupResult => {
        this.cache.set(key, airports);
        return { kind: 'airports', query, airports };
      }),
      // F-90: rate-limited (429), down or offline: the list closes and typing a code still works.
      catchError(() => of<LookupResult>({ kind: 'error' })),
    );
  }

  private apply(result: LookupResult): void {
    if (result.kind === 'none') return;
    if (result.kind === 'error') {
      this.options.set([]);
      this.close();
      if (this.editing()) this.announcement.set(lookupUnavailable);
      return;
    }
    // A late answer for text the customer has since changed or committed is ignored.
    if (!this.editing() || this.text().trim() !== result.query) return;
    this.options.set(result.airports);
    this.active.set(-1);
    const code = manualValue(result.query);
    const exact = airportCode.test(code)
      ? result.airports.find((airport) => airport.code === code)
      : undefined;
    if (exact) {
      // Three letters that are an airport's code: that airport, named on the hint line; no list to choose from.
      this.airport.set(exact);
      this.expanded.set(false);
      this.announcement.set(airportLabel(exact));
    } else if (result.airports.length === 0) {
      this.expanded.set(false);
      this.announcement.set('No airports match');
    } else {
      this.expanded.set(this.focused);
      const count = result.airports.length;
      this.announcement.set(`${count} ${count === 1 ? 'airport' : 'airports'} found`);
    }
  }
}

function sameCity(a: AirportResponse, b: AirportResponse): boolean {
  return a.cityName === b.cityName && a.countryCode === b.countryCode;
}
