import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { button, fillAndSubmit, settle, staffTestProviders } from '../testing';
import { PromoCodes } from './promo-codes';

const url = '/api/admin/v1/pricing/promo-codes';
// As the server sends them, in the session and on a proposal alike: "staff:{id}".
const me = 'staff:0c0de0000000400080000000000000a1';
const other = 'staff:0c0de0000000400080000000000000a2';
const code = (proposedBy: string, status = 'Proposed') => ({
  promoCodeId: 'p1',
  code: 'SUMMER10',
  status,
  product: 'Any',
  currency: 'TND',
  kind: 'Percent',
  value: '10.00',
  maxDiscount: '50.00',
  minimumSpend: null,
  validFrom: '2027-01-01T00:00:00+00:00',
  validUntil: '2027-02-01T00:00:00+00:00',
  maxUses: 100,
  maxUsesPerCustomer: 1,
  usesHeld: 3,
  reason: 'PROMO-1',
  listed: false,
  proposedBy,
  proposedAt: '2027-01-01T09:00:00+00:00',
  decidedBy: null,
  decidedAt: null,
  retiredBy: null,
  retiredAt: null,
});
const all = ['pricing.read', 'pricing.propose', 'pricing.approve'];
const valid = {
  code: 'summer10',
  currency: 'tnd',
  value: '10',
  maxDiscount: '50',
  validFrom: '2027-01-01T00:00',
  validUntil: '2027-02-01T00:00',
  maxUses: '100',
  reason: 'PROMO-1',
};

describe('PromoCodes', () => {
  let http: HttpTestingController;

  const list = () => http.expectOne((r) => r.url === url && r.method === 'GET');
  const post = () => http.expectOne((r) => r.url === url && r.method === 'POST');

  async function render(permissions: string[], codes: object[] = []) {
    TestBed.configureTestingModule({ providers: staffTestProviders(permissions, me) });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(PromoCodes);
    fixture.detectChanges();
    await Promise.resolve();
    list().flush({ promoCodes: codes, nextCursor: null });
    await settle(fixture);
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  async function opened(permissions: string[], item: ReturnType<typeof code>) {
    const page = await render(permissions, [item]);
    button(page.element, 'Open').click();
    await settle(page.fixture);
    http.expectOne(`${url}/p1`).flush({ promoCode: item, usesRedeemed: 2, decisionReason: null });
    await settle(page.fixture);
    return page;
  }

  const form = (element: HTMLElement) =>
    element.querySelector('form.propose-form') as HTMLFormElement;

  afterEach(() => http.verify());

  it('lists codes with their discount and uses, read only without pricing.propose', async () => {
    const { element } = await opened(['pricing.read'], code(other, 'Active'));

    const text = element.textContent?.replace(/\s+/g, ' ') ?? '';
    expect(text).toMatch(/SUMMER10\s*Active\s*10\.00%, at most TND\s*50\.00/);
    expect(text).toContain('3 of 100 held, 2 of them booked; 1 per customer');
    for (const action of ['Propose a promo code', 'Approve code', 'Withdraw', 'Retire code']) {
      expect(button(element, action)).toBeUndefined();
    }
  });

  it('says when there are none, filters by status, and says when the list cannot be read', async () => {
    const { fixture, element } = await render(['pricing.read']);
    expect(element.textContent).toContain('No promo codes yet.');

    const status = element.querySelector('#promo-status') as HTMLSelectElement;
    status.value = 'Retired';
    status.dispatchEvent(new Event('input'));
    await settle(fixture);
    const filtered = list();
    expect(filtered.request.params.get('status')).toBe('Retired');
    filtered.flush(null, { status: 503, statusText: 'Unavailable' });
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('could not be loaded');
  });

  it('F-154: hides approve and reject on one’s own proposal and offers withdraw instead', async () => {
    const { element } = await opened(all, code(me));

    expect(element.textContent).toContain('(you)');
    expect(button(element, 'Approve code')).toBeUndefined();
    expect(button(element, 'Reject code')).toBeUndefined();
    expect(button(element, 'Withdraw proposal')).toBeTruthy();
  });

  it('approves someone else’s proposal with a ticket reference and shows it active', async () => {
    const { fixture, element } = await opened(all, code(other));
    expect(button(element, 'Withdraw proposal')).toBeUndefined();

    fillAndSubmit(button(element, 'Approve code').closest('form') as HTMLFormElement, {
      reason: 'PROMO-1 ok',
    });
    const decision = http.expectOne(`${url}/p1/decisions`);
    expect(decision.request.body).toEqual({ approve: true, reason: 'PROMO-1 ok' });
    decision.flush(code(other, 'Active'));
    await settle(fixture);
    http
      .expectOne(`${url}/p1`)
      .flush({ promoCode: code(other, 'Active'), usesRedeemed: 0, decisionReason: 'PROMO-1 ok' });
    list().flush({ promoCodes: [code(other, 'Active')], nextCursor: null });
    await settle(fixture);

    expect(element.textContent).toContain('SUMMER10 approved');
    expect(button(element, 'Approve code')).toBeUndefined();
    expect(button(element, 'Retire code')).toBeTruthy();
  });

  it('lists a code in the customers’ coupons only when staff tick the box', async () => {
    const { fixture, element } = await render(all);
    button(element, 'Propose a promo code').click();
    await settle(fixture);
    element.querySelector<HTMLInputElement>('#promo-listed')!.click();
    await settle(fixture);
    fillAndSubmit(form(element), valid);
    const sent = post();
    expect(sent.request.body.listed).toBe(true);
    sent.flush({ type: 'x' }, { status: 400, statusText: 'Bad Request' });
    await settle(fixture);
  });

  it('proposes with one key kept for a retry and renewed when the proposal changes', async () => {
    const { fixture, element } = await render(all);
    button(element, 'Propose a promo code').click();
    await settle(fixture);

    fillAndSubmit(form(element), valid);
    const first = post();
    expect(first.request.body).toEqual({
      code: 'SUMMER10',
      product: 'Any',
      currency: 'TND',
      kind: 'Percent',
      value: '10',
      maxDiscount: '50',
      minimumSpend: null,
      validFrom: '2027-01-01T00:00:00.000Z',
      validUntil: '2027-02-01T00:00:00.000Z',
      maxUses: 100,
      maxUsesPerCustomer: 1,
      reason: 'PROMO-1',
      listed: false, // private unless staff tick the box
    });
    const key = first.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    first.flush(null, { status: 503, statusText: 'Unavailable' }); // the answer was lost
    await settle(fixture);

    fillAndSubmit(form(element), {});
    const retry = post();
    expect(retry.request.headers.get('Idempotency-Key')).toBe(key);
    retry.flush(
      { type: 'promo-code-exists', status: 409, title: 'x' },
      { status: 409, statusText: 'Conflict' },
    );
    await settle(fixture);
    expect(element.textContent).toContain('already proposed or active');

    fillAndSubmit(form(element), { code: 'SUMMER11' });
    const changed = post();
    expect(changed.request.headers.get('Idempotency-Key')).not.toBe(key);
    changed.flush(code(me), { status: 201, statusText: 'Created' });
    await settle(fixture);
    http
      .expectOne(`${url}/p1`)
      .flush({ promoCode: code(me), usesRedeemed: 0, decisionReason: null });
    list().flush({ promoCodes: [code(me)], nextCursor: null });
    await settle(fixture);
    expect(element.textContent).toContain('once a different person approves it');
    expect(form(element)).toBeNull();
  });

  it('checks a proposal before sending it', async () => {
    const { fixture, element } = await render(all);
    button(element, 'Propose a promo code').click();
    await settle(fixture);

    for (const [wrong, message] of [
      [{ code: 'AB' }, '4 to 20 letters'],
      [{ value: '100' }, '0.01 to 99.99'],
      [{ maxDiscount: '0' }, 'more than 0'],
      [{ validUntil: '2026-12-31T00:00' }, 'end after the start'],
      [{ maxUsesPerCustomer: '101' }, 'no more per customer'],
      [{ reason: '' }, 'ticket reference'],
    ] as const) {
      fillAndSubmit(form(element), { ...valid, maxUsesPerCustomer: '1', ...wrong });
      await settle(fixture);
      expect(form(element).querySelector('[role="alert"]')?.textContent).toContain(message);
    }
    http.expectNone((r) => r.method === 'POST');
  });

  it('retires an active code', async () => {
    const { fixture, element } = await opened(all, code(me, 'Active'));

    fillAndSubmit(button(element, 'Retire code').closest('form') as HTMLFormElement, {
      reason: 'PROMO-2',
    });
    http.expectOne(`${url}/p1/retirement`).flush(code(me, 'Retired'));
    await settle(fixture);
    http
      .expectOne(`${url}/p1`)
      .flush({ promoCode: code(me, 'Retired'), usesRedeemed: 2, decisionReason: null });
    list().flush({ promoCodes: [code(me, 'Retired')], nextCursor: null });
    await settle(fixture);

    expect(element.textContent).toContain('no new bookings can use it');
    expect(button(element, 'Retire code')).toBeUndefined();
  });
});
