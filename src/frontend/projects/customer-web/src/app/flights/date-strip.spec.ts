import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { DateStrip } from './date-strip';

describe('DateStrip', () => {
  const query = {
    origin: 'TUN',
    destination: 'CDG',
    departureDate: '2027-02-10',
    returnDate: null,
    adults: 1,
    children: 0,
    infants: 0,
    cabin: 'Economy',
  };

  async function render(answer: object | number) {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(DateStrip);
    fixture.componentRef.setInput('query', query);
    const picked: unknown[] = [];
    fixture.componentInstance.pick.subscribe((day) => picked.push(day));
    await fixture.whenStable();
    const request = TestBed.inject(HttpTestingController).expectOne('/api/v1/flights/date-fares');
    if (typeof answer === 'number') {
      request.flush(null, { status: answer, statusText: 'x' });
    } else {
      request.flush(answer);
    }
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
    return { element: fixture.nativeElement as HTMLElement, picked };
  }

  const dates = [
    { departureDate: '2027-02-09', fromPrice: { amount: '130.000', currency: 'TND' } },
    { departureDate: '2027-02-10', fromPrice: { amount: '146.000', currency: 'TND' } },
    { departureDate: '2027-02-11', fromPrice: null },
  ];

  it('shows the server’s price for each day, and searches the day chosen', async () => {
    const { element, picked } = await render({ dates });
    const days = [...element.querySelectorAll<HTMLButtonElement>('button')];
    expect(days.map((d) => d.textContent!.replace(/\s+/g, ' ').trim())).toEqual([
      expect.stringContaining('from TND 130.000'),
      expect.stringContaining('from TND 146.000'),
      expect.stringContaining('No fare'),
    ]);
    expect(days[1].getAttribute('aria-current')).toBe('date');
    expect(days[2].disabled).toBe(true);

    days[1].click(); // already shown
    expect(picked).toEqual([]);
    days[0].click();
    expect(picked).toEqual(['2027-02-09']);
  });

  it.each([[500], [429], [{ dates: [] }]])('is simply not there on %j', async (answer) => {
    const { element } = await render(answer);
    expect(element.querySelector('button')).toBeNull();
    expect(element.querySelector('.skeleton')).toBeNull();
  });
});
