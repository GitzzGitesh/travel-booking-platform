import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { button, fillAndSubmit, settle, staffTestProviders } from '../testing';
import { PricingRules } from './pricing-rules';

const rulesUrl = '/api/admin/v1/pricing/rules';
const changesUrl = '/api/admin/v1/pricing/changes';
const me = 'staff:0c0de0000000400080000000000000a1'; // as the session names the signed-in person
const other = '0c0de000-0000-4000-8000-0000000000a2';
const terms = (markupPercent: string, serviceFeePerBooking: string) => ({
  markupPercent,
  markupFixed: '2.000',
  serviceFeePerBooking,
  serviceFeePerPassenger: '0',
});
const rule = {
  ruleId: 'r1',
  version: 3,
  product: 'Flight',
  currency: 'TND',
  origin: 'TUN',
  destination: 'CDG',
  cabin: null,
  terms: terms('10', '5.000'),
  activeSince: '2026-12-01T08:00:00+00:00',
  lastChangeId: 'c0',
};
const change = (requestedBy: string, changeId = 'c1') => ({
  changeId,
  kind: 'Update',
  status: 'Pending',
  ruleId: 'r1',
  baseVersion: 3,
  product: 'Flight',
  currency: 'TND',
  origin: 'TUN',
  destination: 'CDG',
  cabin: null,
  proposedTerms: terms('12', '7.000'),
  reason: 'PRICE-7',
  requestedBy,
  requestedAt: '2026-12-20T09:00:00+00:00',
  decidedBy: null,
  decidedAt: null,
});

describe('PricingRules', () => {
  let http: HttpTestingController;

  async function render(permissions: string[], changes: object[] = [], rules: object[] = [rule]) {
    TestBed.configureTestingModule({ providers: staffTestProviders(permissions, me) });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(PricingRules);
    fixture.detectChanges();
    await Promise.resolve();
    flushLists(rules, changes);
    await settle(fixture);
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  function flushLists(rules: object[] = [rule], changes: object[] = []) {
    http
      .expectOne((r) => r.url === rulesUrl && r.method === 'GET')
      .flush({ rules, nextCursor: null });
    http
      .expectOne((r) => r.url === changesUrl && r.method === 'GET')
      .flush({ changes, nextCursor: null });
  }

  function proposeForm(element: HTMLElement): HTMLFormElement {
    return element.querySelector('form.propose-form') as HTMLFormElement;
  }

  afterEach(() => http.verify());

  it('lists the active rules with their scope, markup, fee and version, read only without pricing.propose', async () => {
    const { element } = await render(['pricing.read']);

    const text = element.textContent?.replace(/\s+/g, ' ') ?? '';
    expect(text).toContain('Flights in TND, TUN → CDG');
    expect(text).toMatch(/markup 10% \+ TND\s*2\.000 per passenger/);
    expect(text).toMatch(/service fee TND\s*5\.000 per booking/);
    expect(text).toContain('v3');
    expect(button(element, 'Change')).toBeUndefined();
    expect(button(element, 'Propose a new rule')).toBeUndefined();
  });

  it('shows a pending change before and after, with approve and reject for someone else’s proposal', async () => {
    const { element } = await render(['pricing.read', 'pricing.approve'], [change(other)]);

    const text = element.textContent?.replace(/\s+/g, ' ') ?? '';
    expect(text).toMatch(/Before\s*v3: markup 10%.*service fee TND\s*5\.000 per booking/);
    expect(text).toMatch(/After\s*markup 12%.*service fee TND\s*7\.000 per booking/);
    expect(button(element, 'Approve change')).toBeTruthy();
    expect(button(element, 'Reject change')).toBeTruthy();
    expect(button(element, 'Withdraw proposal')).toBeUndefined();
  });

  it('F-67: hides approve and reject on one’s own proposal and offers withdraw instead', async () => {
    const { element } = await render(
      ['pricing.read', 'pricing.propose', 'pricing.approve'],
      [change(me)],
    );

    expect(element.textContent).toContain('(you)');
    expect(button(element, 'Approve change')).toBeUndefined();
    expect(button(element, 'Reject change')).toBeUndefined();
    expect(button(element, 'Withdraw proposal')).toBeTruthy();
  });

  it('does not offer withdraw on someone else’s proposal', async () => {
    const { element } = await render(['pricing.read', 'pricing.propose'], [change(other)]);

    expect(button(element, 'Withdraw proposal')).toBeUndefined();
  });

  it('approves with a ticket reference and reloads the lists', async () => {
    const { fixture, element } = await render(['pricing.read', 'pricing.approve'], [change(other)]);

    const form = button(element, 'Approve change').closest('form') as HTMLFormElement;
    fillAndSubmit(form, { reason: 'PRICE-7 approved' });
    const decision = http.expectOne(`${changesUrl}/c1/decisions`);
    expect(decision.request.body).toEqual({ approve: true, reason: 'PRICE-7 approved' });
    decision.flush({ ...change(other), status: 'Approved' });
    await settle(fixture);
    flushLists([{ ...rule, version: 4, terms: terms('12', '7.000') }], []);
    await settle(fixture);

    expect(element.textContent).toContain('Approved: new prices use it from now on');
    expect(element.textContent).toContain('v4');
  });

  it('maps a self-approval refusal to its message', async () => {
    const { fixture, element } = await render(['pricing.read', 'pricing.approve'], [change(other)]);

    const form = button(element, 'Approve change').closest('form') as HTMLFormElement;
    fillAndSubmit(form, { reason: 'PRICE-7' });
    http
      .expectOne(`${changesUrl}/c1/decisions`)
      .flush(
        { type: 'self-approval-not-allowed', status: 403, title: 'x' },
        { status: 403, statusText: 'Forbidden' },
      );
    await settle(fixture);

    expect(element.querySelector('[role="alert"]')?.textContent).toContain(
      'Nobody approves or rejects their own pricing change.',
    );
  });

  it('proposes a change of a rule at its current version, with a key kept for a retry and renewed when the request changes', async () => {
    const { fixture, element } = await render(['pricing.read', 'pricing.propose']);

    button(element, 'Change').click();
    await settle(fixture);
    fillAndSubmit(proposeForm(element), { markupPercent: '12', reason: 'PRICE-8' });
    const first = http.expectOne((r) => r.url === changesUrl && r.method === 'POST');
    expect(first.request.body).toEqual({
      kind: 'Update',
      ruleId: 'r1',
      baseVersion: 3,
      product: 'Flight',
      currency: 'TND',
      origin: 'TUN',
      destination: 'CDG',
      cabin: null,
      markupPercent: '12',
      markupFixed: '2.000',
      serviceFeePerBooking: '5.000',
      serviceFeePerPassenger: '0',
      reason: 'PRICE-8',
    });
    const key = first.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    first.flush(null, { status: 503, statusText: 'Unavailable' }); // the answer was lost
    await settle(fixture);

    fillAndSubmit(proposeForm(element), {});
    const retry = http.expectOne((r) => r.url === changesUrl && r.method === 'POST');
    expect(retry.request.headers.get('Idempotency-Key')).toBe(key);
    retry.flush(null, { status: 503, statusText: 'Unavailable' });
    await settle(fixture);

    fillAndSubmit(proposeForm(element), { markupPercent: '11' });
    const changed = http.expectOne((r) => r.url === changesUrl && r.method === 'POST');
    expect(changed.request.headers.get('Idempotency-Key')).not.toBe(key);
    changed.flush(change(me), { status: 201, statusText: 'Created' });
    await settle(fixture);
    flushLists([rule], [change(me)]);
    await settle(fixture);

    expect(element.textContent).toContain(
      'Proposed: it applies once a different person approves it.',
    );
    expect(proposeForm(element)).toBeNull();
  });

  it('uses a new key after an idempotency conflict', async () => {
    const { fixture, element } = await render(['pricing.read', 'pricing.propose']);

    button(element, 'Retire').click();
    await settle(fixture);
    fillAndSubmit(proposeForm(element), { reason: 'PRICE-9' });
    const first = http.expectOne((r) => r.url === changesUrl && r.method === 'POST');
    expect(first.request.body).toEqual({
      kind: 'Retire',
      ruleId: 'r1',
      baseVersion: 3,
      product: 'Flight',
      currency: 'TND',
      origin: 'TUN',
      destination: 'CDG',
      cabin: null,
      reason: 'PRICE-9',
    });
    first.flush(
      { type: 'idempotency-conflict', status: 409, title: 'x' },
      { status: 409, statusText: 'Conflict' },
    );
    await settle(fixture);
    expect(element.textContent).toContain('already sent with other details');

    fillAndSubmit(proposeForm(element), {});
    const second = http.expectOne((r) => r.url === changesUrl && r.method === 'POST');
    expect(second.request.headers.get('Idempotency-Key')).not.toBe(
      first.request.headers.get('Idempotency-Key'),
    );
    second.flush(
      { type: 'stale-proposal', status: 409, title: 'x' },
      { status: 409, statusText: 'Conflict' },
    );
    await settle(fixture);
    expect(element.textContent).toContain('The rule changed since this was proposed or read.');
  });

  it('checks a new rule before sending: both airports or neither, and amounts in the server format', async () => {
    const { fixture, element } = await render(['pricing.read', 'pricing.propose'], [], []);

    button(element, 'Propose a new rule').click();
    await settle(fixture);
    fillAndSubmit(proposeForm(element), { currency: 'tnd', origin: 'TUN', reason: 'PRICE-10' });
    await settle(fixture);
    expect(element.textContent).toContain(
      'Give both airports as three-letter IATA codes, or neither.',
    );

    fillAndSubmit(proposeForm(element), { origin: '', serviceFeePerBooking: '-1' });
    await settle(fixture);
    expect(element.textContent).toContain('Give each amount as 0 or more');
    http.expectNone((r) => r.method === 'POST');

    fillAndSubmit(proposeForm(element), { serviceFeePerBooking: '4.5', markupPercent: '8.25' });
    const sent = http.expectOne((r) => r.url === changesUrl && r.method === 'POST');
    expect(sent.request.body).toMatchObject({
      kind: 'Create',
      ruleId: null,
      baseVersion: null,
      product: 'Flight',
      currency: 'TND',
      origin: null,
      destination: null,
      cabin: null,
      markupPercent: '8.25',
      serviceFeePerBooking: '4.5',
    });
    sent.flush(
      { type: 'pricing-change-pending', status: 409, title: 'x' },
      { status: 409, statusText: 'Conflict' },
    );
    await settle(fixture);
    expect(element.textContent).toContain('A change for this scope is already waiting');
  });

  it('withdraws one’s own proposal', async () => {
    const { fixture, element } = await render(['pricing.read', 'pricing.propose'], [change(me)]);

    const form = button(element, 'Withdraw proposal').closest('form') as HTMLFormElement;
    fillAndSubmit(form, { reason: 'PRICE-7 not needed' });
    const withdrawal = http.expectOne(`${changesUrl}/c1/withdrawal`);
    expect(withdrawal.request.body).toEqual({ reason: 'PRICE-7 not needed' });
    withdrawal.flush({ ...change(me), status: 'Withdrawn' });
    await settle(fixture);
    flushLists([rule], []);
    await settle(fixture);

    expect(element.textContent).toContain('Proposal withdrawn');
    expect(element.textContent).toContain('Nothing is waiting.');
  });
});
