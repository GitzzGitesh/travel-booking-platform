import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { CustomerSession } from '../customer-session';
import { PromoCode } from './promo-code';

const url = '/api/v1/orders/o1/promo-code';

describe('PromoCode', () => {
  let http: HttpTestingController;

  async function render(code: string | null = null) {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(PromoCode);
    fixture.componentRef.setInput('orderId', 'o1');
    fixture.componentRef.setInput('code', code);
    const orders: unknown[] = [];
    fixture.componentInstance.changed.subscribe((order) => orders.push(order));
    document.body.append(fixture.nativeElement);
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;
    const settle = async () => {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    };
    const type = (value: string) => {
      const field = element.querySelector('input') as HTMLInputElement;
      field.value = value;
      field.dispatchEvent(new Event('input'));
      return field;
    };
    return { fixture, element, orders, settle, type };
  }

  afterEach(() => http.verify());

  it('applies the code with Enter, never submitting the payment form around it', async () => {
    const { fixture, element, orders, settle, type } = await render();
    const field = type(' summer10 ');

    const enter = new KeyboardEvent('keydown', { key: 'Enter', cancelable: true });
    field.dispatchEvent(enter);
    expect(enter.defaultPrevented).toBe(true);
    await settle();
    expect(fixture.componentInstance.working()).toBe(true);
    expect(element.textContent).toContain('Applying…');

    const sent = http.expectOne(url);
    expect(sent.request.method).toBe('PUT');
    expect(sent.request.body).toEqual({ code: 'summer10' }); // only the code: the server computes
    sent.flush({ orderId: 'o1', promoCode: 'SUMMER10' });
    await settle();
    expect(orders).toEqual([{ orderId: 'o1', promoCode: 'SUMMER10' }]);
    expect(fixture.componentInstance.working()).toBe(false);
  });

  it('shows the applied code with Remove', async () => {
    const { element, orders, settle } = await render('SUMMER10');
    expect(element.textContent).toContain('SUMMER10');

    const remove = element.querySelector('button') as HTMLButtonElement;
    expect(remove.getAttribute('aria-label')).toBe('Remove promo code SUMMER10');
    remove.click();
    await settle();
    const sent = http.expectOne(url);
    expect(sent.request.method).toBe('DELETE');
    sent.flush({ orderId: 'o1', promoCode: null });
    await settle();
    expect(orders).toHaveLength(1);
  });

  it.each([
    [422, { type: 'promo-code-rejected', reason: 'Invalid' }, 'This code isn’t valid.'],
    [422, { type: 'promo-code-rejected', reason: 'MinimumSpendNotMet' }, 'minimum spend'],
    [422, { type: 'promo-code-rejected', reason: 'AlreadyUsed' }, 'already used'],
    [422, { type: 'promo-code-rejected', reason: 'SomethingNew' }, 'This code isn’t valid.'],
    [400, { type: 'x' }, 'This code isn’t valid.'],
    [429, null, 'Wait a minute'],
    [503, { type: 'try-again' }, 'Please try again'],
  ])('F-146: says why on %i %j, and keeps what was typed', async (status, body, text) => {
    const { element, orders, settle, type } = await render();
    type('SUMMER10');
    (element.querySelector('button') as HTMLButtonElement).click();
    await settle();
    http.expectOne(url).flush(body, { status, statusText: 'x' });
    await settle();

    expect(element.querySelector('[role="alert"]')?.textContent).toContain(text);
    expect((element.querySelector('input') as HTMLInputElement).value).toBe('SUMMER10');
    expect(orders).toHaveLength(0);
  });

  it('asks for a code before sending an empty one', async () => {
    const { element, settle } = await render();
    (element.querySelector('button') as HTMLButtonElement).click();
    await settle();
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('Enter a promo code.');
  });

  it('locks once the server says payment has started', async () => {
    const { fixture, element, settle } = await render('SUMMER10');
    (element.querySelector('button') as HTMLButtonElement).click();
    await settle();
    http.expectOne(url).flush({ type: 'payment-started' }, { status: 409, statusText: 'x' });
    await settle();

    expect(fixture.componentInstance.locked()).toBe(true);
    expect(element.textContent).toContain('Payment has started');
    expect(element.querySelector('button')).toBeNull();
  });

  it('signs out when the session has ended', async () => {
    const { element, settle } = await render('SUMMER10');
    (element.querySelector('button') as HTMLButtonElement).click();
    await settle();
    http.expectOne(url).flush(null, { status: 401, statusText: 'x' });
    await settle();
    expect(TestBed.inject(CustomerSession).state().kind).toBe('signed-out');
  });
});
