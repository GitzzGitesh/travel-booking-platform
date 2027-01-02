import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, inject } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { TravellerType } from '@travel-booking/api-client';
import { AddOnsStep } from './add-ons-step';
import { AddOnsStore } from './add-ons-store';
import { AddOnsSummary } from './add-ons-summary';

const tnd = (amount: string) => ({ amount, currency: 'TND' });
const seat = (column: string, price: string | null, adultsOnly = false) => ({
  column,
  kind: adultsOnly ? 'ExtraLegroom' : 'Standard',
  available: price !== null,
  price: price === null ? null : tnd(price),
  adultsOnly,
});
const offered = {
  flights: [
    {
      slice: 0,
      segment: 0,
      seatMap: {
        aircraft: 'Airbus A320',
        columns: ['A', '', 'B'],
        rows: [
          { number: 1, seats: [seat('A', '12'), seat('B', null)] },
          { number: 2, seats: [seat('A', '45', true), seat('B', '12')] },
        ],
      },
      meals: [
        {
          code: 'VGML',
          name: 'Rice bowl',
          description: null,
          diet: 'Vegetarian',
          price: tnd('24'),
        },
        {
          code: 'ZZZZ',
          name: 'House special',
          description: null,
          diet: 'NonVegetarian',
          price: tnd('28'),
        },
      ],
      mealsPerTraveller: 2,
    },
  ],
  bags: [{ slice: 0, options: [{ code: 'XB10', weightKg: 10, price: tnd('45') }] }],
  insurance: { name: 'Insurance', benefits: ['Medical care'], pricePerTraveller: tnd('19.5') },
};
const quote = {
  seats: tnd('12'),
  meals: tnd('0'),
  bags: tnd('0'),
  insurance: tnd('0'),
  total: tnd('12'),
};
const leg = { segments: [{ origin: 'TUN', destination: 'CDG' }] };

@Component({
  imports: [AddOnsStep, AddOnsSummary],
  providers: [AddOnsStore],
  template: '<app-add-ons-step /><app-add-ons-summary />',
})
class Host {
  readonly store = inject(AddOnsStore);
}

describe('AddOnsStep', () => {
  const listUrl = '/api/v1/flights/selected-offers/s1/add-ons';
  const quoteUrl = '/api/v1/flights/selected-offers/s1/add-on-quotes';
  let http: HttpTestingController;

  beforeEach(() => vi.useFakeTimers({ shouldAdvanceTime: true }));
  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  async function opened(answer: object | number = offered) {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(Host);
    const travellers: { name: string; type: TravellerType }[] = [
      { name: 'Ada Testperson', type: 'Adult' },
      { name: 'Bo Testperson', type: 'Child' },
      { name: 'Cy Testperson', type: 'Infant' },
    ];
    fixture.componentInstance.store.open('s1', [leg] as never, travellers);
    const request = http.expectOne(listUrl);
    if (typeof answer === 'number') {
      request.flush(null, { status: answer, statusText: 'Error' });
    } else {
      request.flush(answer);
    }
    const element = fixture.nativeElement as HTMLElement;
    const show = async (wait = 0) => {
      await vi.advanceTimersByTimeAsync(wait);
      fixture.detectChanges();
    };
    await show();
    const byLabel = (label: string) =>
      element.querySelector<HTMLInputElement>(`[aria-label^="${label}"]`)!;
    const click = async (target: HTMLElement) => {
      target.click();
      await show();
    };
    const button = (text: string) =>
      [...element.querySelectorAll('button')].find((b) => b.textContent!.includes(text))!;
    return { element, show, byLabel, click, button };
  }

  it('chooses a seat each, and shows the subtotal the server states', async () => {
    const { element, show, byLabel, click, button } = await opened();
    expect(byLabel('Seat 1B').disabled).toBe(true); // taken

    await click(byLabel('Seat 1A'));
    expect(element.textContent).toContain('Pricing your add-ons…');
    await show(300);
    const first = http.expectOne(quoteUrl);
    expect(first.request.body).toEqual({
      seats: [{ traveller: 0, slice: 0, segment: 0, row: 1, column: 'A' }],
      meals: [],
      bags: [],
      insurance: false,
    });
    first.flush(quote);
    await show();
    expect(element.querySelector('app-add-ons-summary')!.textContent).toMatch(
      /1 seat\s*TND\s12\.000\s*Add-ons subtotal\s*TND\s12\.000/,
    );
    expect(element.textContent).toContain('Not booked or charged yet');

    // The child cannot take the first traveller's seat, nor one in the exit row.
    await click(button('Bo Testperson'));
    expect(byLabel('Seat 1A').disabled).toBe(true);
    expect(byLabel('Seat 1A').getAttribute('aria-label')).toContain('chosen for Ada Testperson');
    expect(byLabel('Seat 2A').disabled).toBe(true);
    await click(byLabel('Seat 2B'));
    expect(element.querySelector('#add-on-seats')!.textContent).toMatch(/2 of 2 chosen[\s\S]*Done/);
    expect(button('Cy Testperson')).toBeUndefined(); // an infant on a lap has no seat

    await show(300);
    http.expectOne(quoteUrl).flush({ ...quote, seats: tnd('24'), total: tnd('24') });
    await click(button('Skip seats'));
    await show(300);
    expect(element.querySelector('app-add-ons-summary')!.textContent).not.toContain('subtotal');
    expect(element.querySelector('#add-on-seats')!.textContent).toContain('Skipped');
    expect(element.querySelector('#add-on-meals')!.getAttribute('aria-expanded')).toBe('true');
  });

  it('prices a run of clicks once, and ignores the answer to an earlier choice', async () => {
    const { element, show, byLabel, click } = await opened();
    await click(byLabel('Seat 1A'));
    await show(300);
    const stale = http.expectOne(quoteUrl);
    await click(byLabel('One more Rice bowl'));
    await click(byLabel('One more Rice bowl'));
    await click(byLabel('One more Rice bowl')); // the airline serves two each: no effect
    await show(300);
    const latest = http.expectOne(quoteUrl);
    expect(latest.request.body.meals).toEqual([
      { traveller: 0, slice: 0, segment: 0, code: 'VGML', quantity: 2 },
    ]);
    latest.flush({ ...quote, meals: tnd('48'), total: tnd('60') });
    stale.flush(quote);
    await show();
    expect(element.querySelector('app-add-ons-summary .sum')!.textContent).toContain('60.000');
  });

  it('filters meals, and shows an icon for a meal without a photo', async () => {
    const { element, click, button } = await opened();
    const names = () => [...element.querySelectorAll('.meals h4')].map((h) => h.textContent);
    expect(names()).toEqual(['Rice bowl', 'House special']);
    expect(element.querySelectorAll('.meals img')).toHaveLength(1);
    await click(button('Non-veg'));
    expect(names()).toEqual(['House special']);
    await click(button('Veg'));
    expect(names()).toEqual(['Rice bowl']);
  });

  it('leaves insurance unanswered until the customer chooses, and sends a bag and a yes', async () => {
    const { element, show, click } = await opened();
    const [yes, no] = element.querySelectorAll<HTMLInputElement>('input[name="insurance"]');
    expect([yes.checked, no.checked]).toEqual([false, false]);
    await click(no);
    await show(300);
    http.expectNone(quoteUrl); // "no" costs nothing
    expect(element.querySelector('#add-on-insurance .done')).not.toBeNull();

    await click(yes);
    await click(element.querySelector<HTMLInputElement>('input[name="bag"][value="XB10"]')!);
    await show(300);
    const request = http.expectOne(quoteUrl);
    expect(request.request.body).toMatchObject({
      bags: [{ traveller: 0, slice: 0, code: 'XB10' }],
      insurance: true,
    });
    request.flush(null, { status: 503, statusText: 'Error' });
    await show();
    // F-164: no amount is shown for choices the server did not price; they stay, and can be priced again.
    expect(element.querySelector('app-add-ons-summary')!.textContent).toContain(
      'We could not price your add-ons. You can still pay for your flight.',
    );
    expect(yes.checked).toBe(true);
    await click(element.querySelector<HTMLButtonElement>('app-add-ons-summary button')!);
    await show(300);
    http.expectOne(quoteUrl).flush({ ...quote, bags: tnd('45'), total: tnd('103.5') });
    await show();
    expect(element.querySelector('app-add-ons-summary .sum')!.textContent).toContain('103.500');
  });

  it('F-164: says the add-ons are optional when they cannot be read, and loads them again', async () => {
    const { element, show, click, button } = await opened(503);
    expect(element.textContent).toContain('They are optional: you can continue to payment.');
    await click(button('Try again'));
    http.expectOne(listUrl).flush(offered);
    await show();
    expect(element.querySelector('#add-on-seats')).not.toBeNull();
  });

  it('shows no section for what the supplier does not sell', async () => {
    const { element } = await opened({ flights: [], bags: [], insurance: null });
    expect(element.querySelector('section')).toBeNull();
    expect(element.textContent).not.toContain('not booked or charged');
  });
});
