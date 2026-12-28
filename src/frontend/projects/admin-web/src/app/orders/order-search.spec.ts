import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { button, fillAndSubmit, staffTestProviders } from '../testing';
import { OrderSearch, validate } from './order-search';

const orderId = '3f0c6b9e-1d2a-4c55-9f86-000000000001';
const order = (id = orderId) => ({
  orderId: id,
  customerId: 'c1',
  createdAt: '2026-12-01T08:30:00+00:00',
  status: 'Confirmed',
  paymentId: null,
  items: [
    {
      itemId: 'i1',
      status: 'Confirmed',
      product: 'Flight',
      bookingReference: '7ZYP7V',
      bookingStartedAt: null,
      providerId: 'mock',
      selectedOfferId: 's1',
      ticketing: null,
      agreedPrice: { amount: '120.00', currency: 'XTS' },
    },
  ],
});

const searchUrl = '/api/admin/v1/orders/search';

describe('OrderSearch', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;

  async function open(permissions: string[], url = '/orders/search') {
    TestBed.configureTestingModule({
      providers: [
        ...staffTestProviders(permissions),
        provideRouter([{ path: 'orders/search', component: OrderSearch }]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url, OrderSearch);
    return harness.routeNativeElement as HTMLElement;
  }

  async function settle(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve));
    harness.detectChanges();
    await harness.fixture.whenStable();
  }

  afterEach(() => http.verify());

  // BO-1: surname search needs customers.read (F-92); without it the field is not offered at all.
  it('offers the surname field only with customers.read', async () => {
    let element = await open(['orders.read']);
    expect(element.querySelector('input[name=surname]')).toBeNull();
    TestBed.resetTestingModule();
    element = await open(['orders.read', 'customers.read']);
    expect(element.querySelector('input[name=surname]')).not.toBeNull();
  });

  it('puts the search in the URL and runs it from there, newest first, with every filter', async () => {
    const element = await open(['orders.read', 'customers.read']);
    fillAndSubmit(element.querySelector('form')!, {
      createdFrom: '2026-12-01',
      createdTo: '2026-12-28',
      surname: ' Testperson ',
    });
    await settle();

    expect(TestBed.inject(Router).url).toBe(
      '/orders/search?surname=Testperson&createdFrom=2026-12-01&createdTo=2026-12-28',
    );
    const request = http.expectOne((r) => r.url === searchUrl);
    expect(request.request.params.get('surname')).toBe('Testperson');
    expect(request.request.params.get('createdFrom')).toBe('2026-12-01');
    expect(request.request.params.get('createdTo')).toBe('2026-12-28');
    expect(request.request.params.get('limit')).toBe('20');
    expect(request.request.params.has('q')).toBe(false);
    request.flush({ orders: [order()], nextCursor: null, surnameMatchesCapped: true });
    await settle();

    const rows = element.querySelectorAll('tbody tr');
    expect(rows.length).toBe(1);
    expect(rows[0].querySelector('a')?.getAttribute('href')).toBe(`/orders/${orderId}`);
    expect(rows[0].textContent).toContain('7ZYP7V');
    expect(rows[0].textContent).toContain('Flight');
    expect(element.querySelector('.alert-warning')?.textContent).toContain('add a date');
    expect(element.querySelector('[role=status]')?.textContent).toContain('1 order found.');
  });

  it('restores the form from the URL and pages with the cursor', async () => {
    const element = await open(
      ['orders.read'],
      '/orders/search?createdFrom=2026-12-01&itemStatus=ManualReview&product=Hotel',
    );
    const first = http.expectOne((r) => r.url === searchUrl);
    expect(first.request.params.get('itemStatus')).toBe('ManualReview');
    expect(first.request.params.get('product')).toBe('Hotel');
    first.flush({ orders: [order()], nextCursor: 'next-1', surnameMatchesCapped: false });
    await settle();

    expect(element.querySelector<HTMLInputElement>('input[name=createdFrom]')?.value).toBe(
      '2026-12-01',
    );
    expect(element.querySelector<HTMLSelectElement>('select[name=itemStatus]')?.value).toBe(
      'ManualReview',
    );
    expect(element.querySelector('[role=status]')?.textContent).toContain('1 or more order');

    button(element, 'Load more').click();
    await Promise.resolve();
    const second = http.expectOne(
      (r) => r.url === searchUrl && r.params.get('cursor') === 'next-1',
    );
    expect(second.request.params.get('itemStatus')).toBe('ManualReview');
    second.flush({
      orders: [order('3f0c6b9e-1d2a-4c55-9f86-000000000002')],
      nextCursor: null,
      surnameMatchesCapped: false,
    });
    await settle();
    expect(element.querySelectorAll('tbody tr').length).toBe(2);
    expect(button(element, 'Load more')).toBeUndefined();
  });

  it('refuses a search without a reference, ticket, surname or date, without asking the server', async () => {
    const element = await open(['orders.read']);
    fillAndSubmit(element.querySelector('form')!, {});
    await settle();
    http.expectNone((r) => r.url === searchUrl);
    expect(element.querySelector('[role=alert]')?.textContent).toContain(
      'a ticket number, a surname or a start date',
    );
  });

  it('marks a malformed field and says what the server refused', async () => {
    const element = await open(['orders.read']);
    fillAndSubmit(element.querySelector('form')!, { ticketNumber: 'x!' });
    await settle();
    http.expectNone((r) => r.url === searchUrl);
    const ticket = element.querySelector('input[name=ticketNumber]')!;
    expect(ticket.getAttribute('aria-invalid')).toBe('true');
    expect(
      element.querySelector(`#${ticket.getAttribute('aria-describedby')}`)?.textContent,
    ).toContain('3 to 20 letters');

    fillAndSubmit(element.querySelector('form')!, { ticketNumber: '9990000000001' });
    await settle();
    http
      .expectOne((r) => r.url === searchUrl)
      .flush({ type: 'customers-read-required' }, { status: 403, statusText: 'Forbidden' });
    await settle();
    expect(element.querySelector('[role=alert]')?.textContent).toContain(
      'may not search by a traveller surname',
    );
  });

  it('checks the date range as the server does', () => {
    const base = {
      q: '',
      ticketNumber: '',
      surname: '',
      createdFrom: '',
      createdTo: '',
      itemStatus: '',
      product: '',
    };
    expect(validate({ ...base, createdTo: '2026-12-01' }, false)).toEqual(new Set(['createdFrom']));
    expect(
      validate({ ...base, createdFrom: '2026-12-02', createdTo: '2026-12-01' }, false),
    ).toEqual(new Set(['createdTo']));
    expect(
      validate({ ...base, createdFrom: '2026-01-01', createdTo: '2026-04-03' }, false),
    ).toEqual(new Set(['createdTo']));
    expect(
      validate({ ...base, createdFrom: '2026-01-01', createdTo: '2026-04-02' }, false).size,
    ).toBe(0);
    expect(validate({ ...base, surname: "O'Brien-Smith" }, true).size).toBe(0);
    expect(validate({ ...base, surname: "'-" }, true)).toEqual(new Set(['surname']));
  });

  it('accepts a ticket number as printed, with a hyphen or spaces', () => {
    const base = {
      q: '',
      ticketNumber: '',
      surname: '',
      createdFrom: '',
      createdTo: '',
      itemStatus: '',
      product: '',
    };
    expect(validate({ ...base, ticketNumber: '999-1234567890' }, false).size).toBe(0);
    expect(validate({ ...base, ticketNumber: '999 1234567890' }, false).size).toBe(0);
    expect(validate({ ...base, ticketNumber: '1-2' }, false)).toEqual(new Set(['ticketNumber']));
  });

  // A common surname: the server stopped before checking every order, so an empty page is not "nothing found".
  it('offers to keep searching when a surname search stopped early', async () => {
    const element = await open(['orders.read', 'customers.read'], '/orders/search?surname=Smith');
    http
      .expectOne((r) => r.url === searchUrl && !r.params.has('cursor'))
      .flush({ orders: [], nextCursor: 'resume-1', surnameMatchesCapped: true });
    await settle();

    expect(element.querySelector('.alert-warning')?.textContent).toContain('Load more');
    expect(element.querySelector('tbody')?.textContent).toContain('No orders match so far.');
    button(element, 'Load more').click();
    await settle();
    const next = http.expectOne(
      (r) => r.url === searchUrl && r.params.get('cursor') === 'resume-1',
    );
    expect(next.request.params.get('surname')).toBe('Smith');
    next.flush({ orders: [order()], nextCursor: null, surnameMatchesCapped: false });
    await settle();

    expect(element.querySelectorAll('tbody tr a').length).toBe(1);
    expect(element.querySelector('.alert-warning')).toBeNull();
  });
});
