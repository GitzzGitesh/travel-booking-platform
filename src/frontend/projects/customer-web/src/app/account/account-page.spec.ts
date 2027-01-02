import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { customerApiInterceptor } from '../customer-session';
import { installDialogShim } from '../ui/dialog.testing';
import type { ProfileResponse } from '@travel-booking/api-client';
import { AccountPage } from './account-page';

const profile: ProfileResponse = {
  displayName: null,
  contactEmail: 'ada@example.com',
  contactPhone: '+21620123456',
  updatedAt: '2026-12-30T10:00:00+00:00',
};
const consent = {
  email: { optedIn: false, wordingVersion: null, changedAt: null },
  wording: { version: 'marketing-shown-v1', text: 'Send me offers by email.' },
};
const noTravellers = {
  travellers: [],
  maxTravellers: 9,
  consentWording: { version: 'traveller-shown-v1', text: 'They agree to be saved.' },
};

const devices = [
  {
    deviceId: 'd1',
    name: 'Chrome on Windows',
    signedInAt: '2026-12-31T08:00:00+00:00',
    lastSeenAt: '2026-12-31T11:00:00+00:00',
    current: true,
  },
  {
    deviceId: 'd2',
    name: 'Safari on iPhone',
    signedInAt: '2026-12-30T08:00:00+00:00',
    lastSeenAt: '2026-12-30T09:00:00+00:00',
    current: false,
  },
];

describe('AccountPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<AccountPage>;

  beforeEach(() => {
    installDialogShim();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    vi.setSystemTime(new Date('2026-12-31T12:00:00Z')); // no test depends on the real date
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([customerApiInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    // Each of these sections reads its own and shows its own error.
    http.match('/api/v1/customers/me/devices');
    http.match('/api/v1/customers/me/deletion-request');
    http.verify();
    vi.useRealTimers();
    document.cookie = 'tb-customer-hint=; Path=/; Max-Age=0';
  });

  const element = () => fixture.nativeElement as HTMLElement;

  async function settle(): Promise<void> {
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
  }

  async function open(account = { profile, consent, travellers: noTravellers }): Promise<void> {
    document.cookie = 'tb-customer-hint=1; Path=/';
    fixture = TestBed.createComponent(AccountPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    http.expectOne('/api/v1/customers/me/profile').flush(account.profile);
    http.expectOne('/api/v1/customers/me/marketing-consent').flush(account.consent);
    http.expectOne('/api/v1/customers/me/travellers').flush(account.travellers);
    await settle();
    http.expectOne('/api/v1/customers/me/devices').flush({ devices });
    http.expectOne('/api/v1/customers/me/deletion-request').flush({ requestedAt: null });
    await settle();
  }

  function button(text: string): HTMLButtonElement {
    const found = [...element().querySelectorAll('button')].find(
      (b) => b.textContent?.trim() === text,
    );
    if (!found) throw new Error(`No button "${text}"`);
    return found;
  }

  it('Signed_out_shows_the_sign_in_prompt_and_asks_the_server_nothing', async () => {
    fixture = TestBed.createComponent(AccountPage);
    fixture.detectChanges();
    await settle();

    expect(element().textContent).toContain('Sign in to manage your details');
    expect(element().querySelector('app-profile-form')).toBeNull();
  });

  it('The_menu_marks_a_section_and_moves_focus_to_its_heading', async () => {
    await open();
    const menu = element().querySelector('nav[aria-label="On this page"]')!;
    const current = () => menu.querySelector('[aria-current="true"]')?.textContent?.trim();
    expect(current()).toBe('Your details');

    button('Saved travellers').click();
    fixture.detectChanges();

    expect(current()).toBe('Saved travellers');
    expect(document.activeElement?.textContent?.trim()).toBe('Saved travellers');
    expect(element().querySelector('.avatar')?.textContent?.trim()).toBe('A');
  });

  it('Shows_a_skeleton_while_loading_then_the_three_sections_and_the_empty_traveller_state', async () => {
    document.cookie = 'tb-customer-hint=1; Path=/';
    fixture = TestBed.createComponent(AccountPage);
    fixture.detectChanges();
    expect(element().textContent).toContain('Loading your account');
    expect(element().querySelectorAll('.sk-section').length).toBe(3);
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    http.expectOne('/api/v1/customers/me/profile').flush(profile);
    http.expectOne('/api/v1/customers/me/marketing-consent').flush(consent);
    http.expectOne('/api/v1/customers/me/travellers').flush(noTravellers);
    await settle();

    expect(element().querySelector<HTMLInputElement>('#profile-email')?.value).toBe(
      'ada@example.com',
    );
    expect(element().querySelector('.phone .code')?.textContent).toContain('+216');
    expect(element().querySelector<HTMLInputElement>('#profile-phone')?.value).toBe('20123456');
    expect(element().textContent).toContain('never a passport or ID number');
    expect(element().textContent).toContain('Send me offers by email.');
    expect(element().textContent).toContain('Always sent');
  });

  it('An_error_offers_a_retry_that_loads_again', async () => {
    document.cookie = 'tb-customer-hint=1; Path=/';
    fixture = TestBed.createComponent(AccountPage);
    fixture.detectChanges();
    await settle();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await settle();
    http
      .expectOne('/api/v1/customers/me/profile')
      .flush(null, { status: 500, statusText: 'Server Error' });
    http.expectOne('/api/v1/customers/me/marketing-consent').flush(consent);
    http.expectOne('/api/v1/customers/me/travellers').flush(noTravellers);
    await settle();
    expect(element().querySelector('[role="alert"]')?.textContent).toContain(
      'could not load your account',
    );

    button('Try again').click();
    await settle();
    http.expectOne('/api/v1/customers/me/profile').flush(profile);
    http.expectOne('/api/v1/customers/me/marketing-consent').flush(consent);
    http.expectOne('/api/v1/customers/me/travellers').flush(noTravellers);
    await settle();

    expect(element().querySelector('app-profile-form')).not.toBeNull();
  });

  it('Saving_the_profile_sends_E164_and_announces_it', async () => {
    await open();
    const name = element().querySelector<HTMLInputElement>('#profile-name')!;
    name.value = 'Ada';
    name.dispatchEvent(new Event('input'));
    const phone = element().querySelector<HTMLInputElement>('#profile-phone')!;
    phone.value = '20 999 888';
    phone.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    button('Save details').click();
    await settle();
    const put = http.expectOne('/api/v1/customers/me/profile');
    expect(put.request.method).toBe('PUT');
    expect(put.request.headers.get('X-TB-Customer-Csrf')).toBe('1');
    expect(put.request.body).toEqual({
      displayName: 'Ada',
      contactEmail: 'ada@example.com',
      contactPhone: '+21620999888',
    });
    put.flush({ ...profile, displayName: 'Ada', contactPhone: '+21620999888' });
    await settle();

    expect(element().querySelector('app-profile-form [role="status"]')?.textContent).toContain(
      'Your details are saved.',
    );
  });

  it('The_marketing_box_starts_unchecked_and_the_save_sends_the_shown_wording_version', async () => {
    await open();
    const box = element().querySelector<HTMLInputElement>(
      'app-marketing-preference input:not([disabled])',
    )!;
    expect(box.checked).toBe(false);

    box.click();
    fixture.detectChanges();
    button('Save preferences').click();
    await settle();
    const put = http.expectOne('/api/v1/customers/me/marketing-consent');
    expect(put.request.body).toEqual({ optIn: true, wordingVersion: 'marketing-shown-v1' });
    put.flush({
      ...consent,
      email: {
        optedIn: true,
        wordingVersion: 'marketing-shown-v1',
        changedAt: '2026-12-31T09:00:00+00:00',
      },
    });
    await settle();

    expect(element().textContent).toContain('You agreed to offers by email on 31 December 2026');
  });

  it('An_opt_in_without_a_contact_email_points_to_the_profile_and_sends_nothing', async () => {
    await open({ profile: { ...profile, contactEmail: null }, consent, travellers: noTravellers });
    element()
      .querySelector<HTMLInputElement>('app-marketing-preference input:not([disabled])')!
      .click();
    fixture.detectChanges();

    button('Save preferences').click();
    await settle();

    expect(element().textContent).toContain('Add a contact email to your details first.');
  });

  it('The_traveller_dialog_reuses_its_id_on_retry_and_a_new_dialog_gets_a_new_id', async () => {
    await open();
    button('Add a traveller').click();
    fixture.detectChanges();
    const dialog = element().querySelector<HTMLDialogElement>('dialog.traveller-editor')!;
    const born = (...parts: string[]) =>
      dialog.querySelectorAll<HTMLInputElement>('app-date-field input').forEach((input, i) => {
        input.value = parts[i];
        input.dispatchEvent(new Event('input'));
      });
    const fill = (name: string, value: string) => {
      const input = dialog.querySelector<HTMLInputElement>(`[formcontrolname="${name}"]`)!;
      input.value = value;
      input.dispatchEvent(new Event('input'));
    };
    fill('givenNames', 'Grace');
    fill('surname', 'Hopper');
    born('09', '12', '1990');
    dialog.querySelector<HTMLInputElement>('input[value="Female"]')!.click();
    dialog.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click();
    fixture.detectChanges();

    button('Save traveller').click();
    await settle();
    const first = http.expectOne((r) => r.url.startsWith('/api/v1/customers/me/travellers/'));
    expect(first.request.body).toMatchObject({
      givenNames: 'Grace',
      dateOfBirth: '1990-12-09',
      gender: 'Female',
      consentWordingVersion: 'traveller-shown-v1',
    });
    first.flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(dialog.textContent).toContain('could not save this traveller');

    button('Save traveller').click();
    await settle();
    const retry = http.expectOne((r) => r.url.startsWith('/api/v1/customers/me/travellers/'));
    expect(retry.request.url).toBe(first.request.url);
    const id = first.request.url.split('/').at(-1)!;
    retry.flush(
      {
        travellerId: id,
        givenNames: 'Grace',
        surname: 'Hopper',
        dateOfBirth: '1990-12-09',
        gender: 'Female',
        consentWordingVersion: 'traveller-shown-v1',
        consentedAt: '2026-12-31T09:00:00+00:00',
      },
      { status: 201, statusText: 'Created' },
    );
    await settle();
    expect(element().querySelector('.list')?.textContent).toContain('Grace Hopper');
    expect(dialog.open).toBe(false);

    button('Add a traveller').click();
    fixture.detectChanges();
    fill('givenNames', 'Ada');
    fill('surname', 'Lovelace');
    born('01', '01', '1985');
    dialog.querySelector<HTMLInputElement>('input[value="Female"]')!.click();
    dialog.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click();
    fixture.detectChanges();
    button('Save traveller').click();
    await settle();
    const next = http.expectOne((r) => r.url.startsWith('/api/v1/customers/me/travellers/'));
    expect(next.request.url).not.toBe(first.request.url);
    next.flush(null, { status: 409, statusText: 'Conflict' });
    await settle();
  });

  it('A_traveller_is_saved_only_with_the_consent_box_ticked', async () => {
    await open();
    button('Add a traveller').click();
    fixture.detectChanges();

    button('Save traveller').click();
    await settle();

    expect(element().querySelector('dialog.traveller-editor')?.textContent).toContain(
      'Please confirm the traveller agrees',
    );
  });
});
