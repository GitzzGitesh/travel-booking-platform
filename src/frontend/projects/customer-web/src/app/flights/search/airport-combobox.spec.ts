import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ChangeDetectionStrategy, Component, PLATFORM_ID, viewChild } from '@angular/core';
import { type ComponentFixture, TestBed } from '@angular/core/testing';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import type { AirportResponse } from '@travel-booking/api-client';
import { AirportCombobox, lookupDebounceMs, lookupUnavailable } from './airport-combobox';

const lookupUrl = '/api/v1/flights/airports';

function airport(
  code: string,
  name: string,
  cityName: string,
  countryCode = 'GB',
): AirportResponse {
  return { code, name, cityName, countryCode, timeZone: 'Europe/London' };
}

const tun = airport('TUN', 'Tunis-Carthage International Airport', 'Tunis', 'TN');
const london = [
  airport('LHR', 'Heathrow Airport', 'London'),
  airport('LGW', 'Gatwick Airport', 'London'),
  airport('STN', 'Stansted Airport', 'London'),
  airport('LTN', 'Luton Airport', 'London'),
];

/** The page's use: a required code with the page's pattern validator. */
@Component({
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, AirportCombobox],
  template: `<form>
    <label for="origin">From</label>
    <app-airport-combobox inputId="origin" label="From" [formControl]="control" />
  </form>`,
})
class Host {
  readonly control = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required, Validators.pattern(/^[A-Za-z]{3}$/)],
  });
  readonly box = viewChild.required(AirportCombobox);
}

describe('AirportCombobox', () => {
  let fixture: ComponentFixture<Host>;
  let host: Host;
  let http: HttpTestingController;
  let element: HTMLElement;

  async function create(platform = 'browser'): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [Host],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: PLATFORM_ID, useValue: platform },
      ],
    }).compileComponents();
    fixture = TestBed.createComponent(Host);
    host = fixture.componentInstance;
    http = TestBed.inject(HttpTestingController);
    element = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  }

  beforeEach(() => {
    vi.useFakeTimers({
      toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'],
    });
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  const input = () => element.querySelector<HTMLInputElement>('#origin')!;
  const listbox = () => element.querySelector<HTMLElement>('[role="listbox"]')!;
  const options = () => [...element.querySelectorAll<HTMLElement>('[role="option"]')];
  const liveText = () => element.querySelector('[aria-live="polite"]')!.textContent!.trim();

  function type(value: string): void {
    input().dispatchEvent(new FocusEvent('focus'));
    input().value = value;
    input().dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  function key(name: string, init: KeyboardEventInit = {}): KeyboardEvent {
    const event = new KeyboardEvent('keydown', { key: name, cancelable: true, ...init });
    input().dispatchEvent(event);
    fixture.detectChanges();
    return event;
  }

  function blur(): void {
    input().dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();
  }

  /** The debounce runs out and the lookup is asked for `query`. */
  function lookup(query: string, limit = 8) {
    vi.advanceTimersByTime(lookupDebounceMs);
    const request = http.expectOne((r) => r.url === lookupUrl);
    expect(request.request.params.get('query')).toBe(query);
    expect(request.request.params.get('limit')).toBe(String(limit));
    return request;
  }

  function answer(query: string, airports: AirportResponse[]): void {
    lookup(query).flush({ airports });
    fixture.detectChanges();
  }

  it('is an ARIA combobox that controls its list', async () => {
    await create();
    expect(input().getAttribute('role')).toBe('combobox');
    expect(input().getAttribute('aria-autocomplete')).toBe('list');
    expect(input().getAttribute('aria-expanded')).toBe('false');
    expect(input().getAttribute('aria-controls')).toBe('origin-listbox');
    expect(listbox().id).toBe('origin-listbox');
    expect(listbox().getAttribute('aria-label')).toBe('From suggestions');
    expect(listbox().hidden).toBe(true);
  });

  it('F90_lookup_error_keeps_manual_code_entry_and_announces_it', async () => {
    await create();
    type('tun');
    // The form holds the code at once, whatever the lookup does.
    expect(host.control.value).toBe('TUN');

    lookup('tun').flush(null, { status: 500, statusText: 'Server Error' });
    fixture.detectChanges();

    expect(listbox().hidden).toBe(true);
    expect(liveText()).toBe(lookupUnavailable);
    blur();
    // Leaving the field asks for the code's name once more; the lookup is still down, and nothing else changes.
    http
      .expectOne((r) => r.url === lookupUrl)
      .flush(null, { status: 503, statusText: 'Unavailable' });
    fixture.detectChanges();
    expect(host.control.value).toBe('TUN');
    expect(input().value).toBe('TUN');
    expect(host.control.valid).toBe(true);
  });

  it('429_announces_unavailable', async () => {
    await create();
    type('Tunis');
    lookup('Tunis').flush(
      { type: 'rate-limited', status: 429 },
      { status: 429, statusText: 'Too Many Requests' },
    );
    fixture.detectChanges();

    expect(input().getAttribute('aria-expanded')).toBe('false');
    expect(liveText()).toBe(lookupUnavailable);
    expect(input().disabled).toBe(false);
  });

  it('Free_text_without_selection_stays_invalid', async () => {
    await create();
    type('Tunis');
    answer('Tunis', [tun]);
    blur();

    expect(host.control.value).toBe('Tunis');
    expect(host.control.invalid).toBe(true);
    expect(host.control.touched).toBe(true);
    expect(host.box().airport()).toBeNull();
  });

  it('ArrowDown_Enter_selects_and_writes_code', async () => {
    await create();
    type('Tunis');
    answer('Tunis', [tun]);

    expect(input().getAttribute('aria-expanded')).toBe('true');
    expect(listbox().hidden).toBe(false);
    expect(liveText()).toBe('1 airport found');
    // Named by what is seen: the airport, its place and its code.
    expect(options()[0].hasAttribute('aria-label')).toBe(false);
    expect(options()[0].textContent?.replace(/\s+/g, ' ').trim()).toMatch(
      /^Tunis-Carthage International Airport ?Tunis, Tunisia ?TUN$/,
    );

    key('ArrowDown');
    expect(input().getAttribute('aria-activedescendant')).toBe('origin-option-0');
    expect(options()[0].getAttribute('aria-selected')).toBe('true');

    const enter = key('Enter');
    expect(enter.defaultPrevented).toBe(true);
    expect(host.control.value).toBe('TUN');
    expect(input().value).toBe('TUN');
    expect(input().getAttribute('aria-expanded')).toBe('false');
    expect(input().hasAttribute('aria-activedescendant')).toBe(false);
    expect(host.box().airport()?.name).toBe('Tunis-Carthage International Airport');
  });

  it('chooses an option with the pointer without taking focus from the field', async () => {
    await create();
    type('lon');
    answer('lon', london);

    const mousedown = new MouseEvent('mousedown', { bubbles: true, cancelable: true });
    options()[1].dispatchEvent(mousedown);
    expect(mousedown.defaultPrevented).toBe(true);
    options()[1].click();
    fixture.detectChanges();

    expect(host.control.value).toBe('LGW');
    expect(listbox().hidden).toBe(true);
  });

  it('Enter with no active option commits the typed code and lets the form submit', async () => {
    await create();
    type('lhr');
    const enter = key('Enter');

    expect(enter.defaultPrevented).toBe(false);
    expect(host.control.value).toBe('LHR');
    expect(input().value).toBe('LHR');
    // The typed lookup is dropped; the code's own name is asked for instead, and no list opens.
    const request = http.expectOne((r) => r.url === lookupUrl);
    expect(request.request.params.get('query')).toBe('LHR');
    request.flush({ airports: [london[0]] });
    vi.advanceTimersByTime(lookupDebounceMs);
    fixture.detectChanges();
    expect(listbox().hidden).toBe(true);
    expect(host.box().airport()?.name).toBe('Heathrow Airport');
  });

  it('Escape_closes_then_clears', async () => {
    await create();
    type('lon');
    answer('lon', london);
    expect(listbox().hidden).toBe(false);

    expect(key('Escape').defaultPrevented).toBe(true);
    expect(listbox().hidden).toBe(true);
    expect(input().value).toBe('lon');

    key('Escape');
    expect(input().value).toBe('');
    expect(host.control.value).toBe('');
  });

  it('moves through the options with Up and Down, wrapping, and opens with Alt+Down without moving', async () => {
    await create();
    type('Lond');
    answer('Lond', london);
    key('Escape');

    key('ArrowDown', { altKey: true });
    expect(input().getAttribute('aria-expanded')).toBe('true');
    expect(input().hasAttribute('aria-activedescendant')).toBe(false);

    key('ArrowUp');
    expect(input().getAttribute('aria-activedescendant')).toBe('origin-option-3');
    key('ArrowDown');
    expect(input().getAttribute('aria-activedescendant')).toBe('origin-option-0');

    key('Tab');
    expect(input().getAttribute('aria-expanded')).toBe('false');
    blur();
    expect(host.control.value).toBe('Lond');
  });

  it('opening with ArrowUp scrolls the last option into view once the list is shown', async () => {
    await create();
    type('Lond');
    answer('Lond', london);
    key('Escape');
    expect(listbox().hidden).toBe(true);

    // jsdom has no scrollIntoView: record each call, and whether the list was still hidden when it ran.
    const scrolled: { id: string; listHidden: boolean; options: unknown }[] = [];
    Object.defineProperty(HTMLElement.prototype, 'scrollIntoView', {
      configurable: true,
      value(this: HTMLElement, options?: unknown) {
        scrolled.push({ id: this.id, listHidden: listbox().hasAttribute('hidden'), options });
      },
    });
    try {
      key('ArrowUp');
      expect(input().getAttribute('aria-activedescendant')).toBe('origin-option-3');
      expect(scrolled).toEqual([
        { id: 'origin-option-3', listHidden: false, options: { block: 'nearest' } },
      ]);
    } finally {
      delete (HTMLElement.prototype as { scrollIntoView?: unknown }).scrollIntoView;
    }
  });

  it('Three_letters_on_blur_commit_uppercase_code', async () => {
    await create();
    type('cdg');
    blur();

    expect(host.control.value).toBe('CDG');
    expect(input().value).toBe('CDG');
    expect(host.control.valid).toBe(true);
    // The lookup asked for while typing is dropped (the debounce had not run out); the code's name is looked up.
    const request = http.expectOne((r) => r.url === lookupUrl);
    expect(request.request.params.get('query')).toBe('CDG');
    expect(request.request.params.get('limit')).toBe('1');
    request.flush({
      airports: [airport('CDG', 'Paris Charles de Gaulle Airport', 'Paris', 'FR')],
    });
    vi.advanceTimersByTime(lookupDebounceMs);
    expect(host.box().airport()?.code).toBe('CDG');
  });

  it('three letters that are an airport code name it and keep the list closed', async () => {
    await create();
    type('tun');
    answer('tun', [tun]);

    expect(listbox().hidden).toBe(true);
    expect(host.box().airport()?.code).toBe('TUN');
    expect(liveText()).toBe('Tunis-Carthage International Airport, Tunis, Tunisia (TUN)');
  });

  it('No_match_is_announced_and_opens_no_list', async () => {
    await create();
    type('zzzz');
    answer('zzzz', []);

    expect(listbox().hidden).toBe(true);
    expect(liveText()).toBe('No airports match');
  });

  it('writeValue_resolves_the_name', async () => {
    await create();
    host.control.setValue('TUN');
    fixture.detectChanges();
    expect(input().value).toBe('TUN');

    const request = http.expectOne((r) => r.url === lookupUrl);
    expect(request.request.params.get('query')).toBe('TUN');
    expect(request.request.params.get('limit')).toBe('1');
    request.flush({ airports: [tun] });
    expect(host.box().airport()?.name).toBe('Tunis-Carthage International Airport');

    // Known now: setting it again asks nothing.
    host.control.setValue('');
    host.control.setValue('TUN');
    expect(host.box().airport()?.code).toBe('TUN');
  });

  it('never looks anything up during the server render', async () => {
    await create('server');
    host.control.setValue('TUN');
    fixture.detectChanges();
    vi.advanceTimersByTime(lookupDebounceMs);

    http.expectNone((r) => r.url === lookupUrl);
    expect(input().value).toBe('TUN');
  });

  it('Debounces_and_caches_queries', async () => {
    await create();
    type('tu');
    vi.advanceTimersByTime(lookupDebounceMs / 2);
    type('tun');
    vi.advanceTimersByTime(lookupDebounceMs / 2);
    type('tuni');
    answer('tuni', [tun]);

    // One or two letters too few, digits or markup: nothing is asked.
    type('t');
    type('12');
    type('<b>');
    vi.advanceTimersByTime(lookupDebounceMs);
    http.expectNone((r) => r.url === lookupUrl);

    type('lo');
    answer('lo', london);
    type('tuni');
    vi.advanceTimersByTime(lookupDebounceMs);
    fixture.detectChanges();
    http.expectNone((r) => r.url === lookupUrl);
    expect(options()).toHaveLength(1);
  });

  it('Groups_a_multi_airport_city', async () => {
    await create();
    type('London');
    answer('London', [...london, tun]);

    const groups = [...element.querySelectorAll<HTMLElement>('[role="group"]')];
    expect(groups).toHaveLength(1);
    const heading = element.querySelector(`#${groups[0].getAttribute('aria-labelledby')}`)!;
    expect(heading.textContent!.trim()).toBe('London');
    expect(groups[0].querySelectorAll('[role="option"]')).toHaveLength(4);
    // The lone airport stands outside any group.
    expect(options()).toHaveLength(5);
    expect(options()[4].closest('[role="group"]')).toBeNull();
    expect(liveText()).toBe('5 airports found');
  });
});
