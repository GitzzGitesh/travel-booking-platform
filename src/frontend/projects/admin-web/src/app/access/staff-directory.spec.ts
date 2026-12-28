import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { button, fillAndSubmit, settle, staffTestProviders } from '../testing';
import { StaffDirectory } from './staff-directory';

const staffId = '7a1c00000000400080000000000000a1';
const member = {
  staffId,
  displayName: 'Local staff a1',
  email: 'a1@staff.test.invalid',
  amadeusSign: null,
  createdAt: '2026-12-01T08:30:00+00:00',
  profileUpdatedAt: '2026-12-28T08:30:00+00:00',
};
const listUrl = '/api/admin/v1/access/staff';
const signUrl = `/api/admin/v1/access/staff/${staffId}/amadeus-sign`;

describe('StaffDirectory', () => {
  let http: HttpTestingController;

  async function render(permissions: string[]) {
    TestBed.configureTestingModule({ providers: staffTestProviders(permissions) });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(StaffDirectory);
    fixture.detectChanges();
    await Promise.resolve();
    http
      .expectOne((r) => r.url === listUrl)
      .flush({
        staff: [member, { ...member, staffId: 'b2', displayName: null, email: null }],
        nextCursor: null,
      });
    await settle(fixture);
    return { fixture, element: fixture.nativeElement as HTMLElement };
  }

  afterEach(() => http.verify());

  it('lists names, emails and signs, and offers no edit without access.staff.manage', async () => {
    const { element } = await render(['access.staff.read', 'access.grants.request']);
    const rows = element.querySelectorAll('tbody tr');
    expect(rows.length).toBe(2);
    expect(rows[0].textContent).toContain('Local staff a1');
    expect(rows[0].textContent).toContain('a1@staff.test.invalid');
    expect(rows[0].textContent).toContain('None');
    expect(rows[1].textContent).toContain('Not recorded');
    expect(element.querySelectorAll('th').length).toBe(5);
    expect(button(element, 'Set sign')).toBeUndefined();
  });

  it('sets a sign with a reason and shows the saved value', async () => {
    const { fixture, element } = await render(['access.staff.read', 'access.staff.manage']);
    button(element, 'Set sign').click();
    await settle(fixture);
    const editor = element.querySelector<HTMLElement>('#amadeus-sign-editor')!;
    expect(editor.querySelector('h2')?.textContent).toContain('Local staff a1');
    expect(document.activeElement?.id).toBe('amadeus-sign');

    const sign = editor.querySelector<HTMLInputElement>('#amadeus-sign')!;
    sign.value = 'ab12';
    sign.dispatchEvent(new Event('input'));
    fillAndSubmit(editor.querySelector('form')!, { reason: 'TICKET-1' });
    await Promise.resolve();
    const put = http.expectOne(signUrl);
    expect(put.request.method).toBe('PUT');
    expect(put.request.body).toEqual({ sign: 'ab12', reason: 'TICKET-1' });
    put.flush({ ...member, amadeusSign: 'AB12' });
    await settle(fixture);

    expect(element.querySelector('[role=status]')?.textContent).toContain(
      'Amadeus sign AB12 saved for Local staff a1.',
    );
    expect(element.querySelector('tbody tr')?.textContent).toContain('AB12');
    expect(element.querySelector('#amadeus-sign-editor')).toBeNull();
  });

  it('refuses a malformed sign without asking the server, and says when another person has it', async () => {
    const { fixture, element } = await render(['access.staff.read', 'access.staff.manage']);
    button(element, 'Set sign').click();
    await settle(fixture);
    const editor = element.querySelector<HTMLElement>('#amadeus-sign-editor')!;
    const sign = editor.querySelector<HTMLInputElement>('#amadeus-sign')!;

    sign.value = 'A';
    sign.dispatchEvent(new Event('input'));
    fillAndSubmit(editor.querySelector('form')!, { reason: 'TICKET-1' });
    await settle(fixture);
    http.expectNone(signUrl);
    expect(sign.getAttribute('aria-invalid')).toBe('true');

    sign.value = 'TAKEN';
    sign.dispatchEvent(new Event('input'));
    fillAndSubmit(editor.querySelector('form')!, { reason: 'TICKET-1' });
    await Promise.resolve();
    http
      .expectOne(signUrl)
      .flush({ type: 'amadeus-sign-taken' }, { status: 409, statusText: 'Conflict' });
    await settle(fixture);
    expect(element.querySelector('.alert-error')?.textContent).toContain(
      'Another staff member already has this Amadeus sign.',
    );
    expect(element.querySelector('#amadeus-sign-editor')).not.toBeNull();
  });

  it('clears a sign when the field is empty', async () => {
    const { fixture, element } = await render(['access.staff.read', 'access.staff.manage']);
    button(element, 'Set sign').click();
    await settle(fixture);
    const editor = element.querySelector<HTMLElement>('#amadeus-sign-editor')!;
    fillAndSubmit(editor.querySelector('form')!, { reason: 'TICKET-2' });
    await Promise.resolve();
    const put = http.expectOne(signUrl);
    expect(put.request.body).toEqual({ sign: null, reason: 'TICKET-2' });
    put.flush(member);
    await settle(fixture);
    expect(element.querySelector('[role=status]')?.textContent).toContain('cleared');
  });
});
