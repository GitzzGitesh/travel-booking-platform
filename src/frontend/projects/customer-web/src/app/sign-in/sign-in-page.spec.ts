import { signal } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { Meta } from '@angular/platform-browser';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import type { CustomerSignInOptionsResponse } from '@travel-booking/api-client';
import { CustomerSession, DEVELOPMENT_BUILD } from '../customer-session';
import { SignInPage } from './sign-in-page';

describe('SignInPage', () => {
  let fixture: ComponentFixture<SignInPage>;
  let session: {
    signedIn: ReturnType<typeof signal<boolean>>;
    load: ReturnType<typeof vi.fn>;
    options: ReturnType<typeof vi.fn>;
    signIn: ReturnType<typeof vi.fn>;
  };

  const element = () => fixture.nativeElement as HTMLElement;
  const text = () => element().textContent!.replace(/\s+/g, ' ');
  const button = (label: string) =>
    [...element().querySelectorAll('button')].find((b) => b.textContent?.trim() === label)!;

  const choose = (label: string) => {
    [...element().querySelectorAll('label')]
      .find((l) => l.textContent?.trim() === label)!
      .querySelector('input')!
      .click();
    fixture.detectChanges();
  };

  async function open(
    query: Record<string, string>,
    options: Promise<CustomerSignInOptionsResponse> = Promise.resolve({
      available: true,
    }),
    { signedIn = false, developmentBuild = false } = {},
  ): Promise<Router> {
    session = {
      signedIn: signal(signedIn),
      load: vi.fn(() => Promise.resolve()),
      options: vi.fn(() => options),
      signIn: vi.fn(() => Promise.resolve()),
    };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: CustomerSession, useValue: session },
        { provide: DEVELOPMENT_BUILD, useValue: developmentBuild },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { queryParamMap: convertToParamMap(query) } },
        },
      ],
    });
    const router = TestBed.inject(Router);
    vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    fixture = TestBed.createComponent(SignInPage);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return router;
  }

  it('Offers_sign_in_and_create_account_and_returns_to_the_page_it_came_from', async () => {
    await open({ returnUrl: '/trips?tab=past' });

    expect(element().querySelector('h1')?.textContent).toBe('Welcome back');
    expect(element().querySelector('input[type="password"]')).toBeNull(); // the tenant's page asks for it
    expect(element().querySelector('[role="alert"]')).toBeNull();
    expect(button('Sign in').disabled).toBe(false);
    expect(TestBed.inject(Meta).getTag('name="robots"')?.content).toBe('noindex');

    choose('Create account');
    expect(element().querySelector('h1')?.textContent).toBe('Create your account');
    button('Create account').click();
    expect(session.signIn).toHaveBeenCalledExactlyOnceWith('/trips?tab=past', 'sign-up');
    fixture.detectChanges();
    expect(button('Create account').disabled).toBe(true); // one sign-in at a time
  });

  it('Signs_in_to_an_existing_account', async () => {
    await open({ returnUrl: '/account' });

    button('Sign in').click();

    expect(session.signIn).toHaveBeenCalledExactlyOnceWith('/account', 'sign-in');
  });

  it('Disables_both_buttons_until_the_server_says_whether_sign_in_is_available', async () => {
    await open({}, new Promise(() => undefined));

    expect(text()).toContain('Checking sign-in');
    expect(button('Sign in').disabled).toBe(true);
    choose('Create account');
    expect(button('Create account').disabled).toBe(true);
  });

  it.each([
    ['cancelled', 'Sign-in was cancelled. You can try again whenever you are ready.'],
    ['failed', 'We could not sign you in. Please try again.'],
    ['unavailable', 'Sign-in is not available right now.'],
  ])('Shows_the_%s_message (F-131)', async (error, message) => {
    await open({ error, returnUrl: '/trips' });

    const alert = element().querySelector('[role="alert"]')!;
    expect(alert.textContent?.trim()).toContain(message);
    expect(button('Sign in').disabled).toBe(false); // the customer can try again at once
  });

  it('Never_shows_an_error_it_does_not_know', async () => {
    await open({ error: '<b>Call +1 555 0100</b>' });

    expect(element().querySelector('[role="alert"]')).toBeNull();
    expect(text()).not.toContain('555');
  });

  it('Without_a_tenant_says_so_once_asked_to_sign_in_and_goes_nowhere (F-132)', async () => {
    await open({}, Promise.resolve({ available: false }));
    expect(element().querySelector('[role="alert"]')).toBeNull(); // nobody is met by an error

    button('Sign in').click();
    fixture.detectChanges();
    expect(element().querySelector('[role="alert"]')?.textContent).toContain(
      'Sign-in is not available right now',
    );
    choose('Create account');
    button('Create account').click();
    expect(session.signIn).not.toHaveBeenCalled();
  });

  it('Counts_an_unreadable_answer_as_unavailable', async () => {
    await open({}, Promise.reject(new Error('offline')));

    button('Sign in').click();
    fixture.detectChanges();
    expect(element().querySelector('[role="alert"]')?.textContent).toContain('not available');
    expect(session.signIn).not.toHaveBeenCalled();
  });

  it('Keeps_the_buttons_in_a_development_build_for_the_local_stand_in', async () => {
    await open({}, Promise.resolve({ available: false }), {
      developmentBuild: true,
    });

    expect(button('Sign in').disabled).toBe(false);
  });

  it.each([
    ['//evil.example'],
    ['/\\evil.example'],
    ['https://evil.example/'],
    ['/sign-in?returnUrl=%2Ftrips'], // the loop guard
    [''],
  ])('Returns_only_to_a_local_path_never_%s (F-133)', async (returnUrl) => {
    await open({ returnUrl });

    button('Sign in').click();

    expect(session.signIn).toHaveBeenCalledExactlyOnceWith('/', 'sign-in');
  });

  it('Goes_straight_back_when_already_signed_in', async () => {
    const router = await open({ returnUrl: '/trips' }, undefined, { signedIn: true });

    expect(router.navigateByUrl).toHaveBeenCalledExactlyOnceWith('/trips', { replaceUrl: true });
  });

  it('Goes_home_when_already_signed_in_and_the_return_path_is_the_sign_in_page', async () => {
    const router = await open({ returnUrl: '/sign-in' }, undefined, { signedIn: true });

    expect(router.navigateByUrl).toHaveBeenCalledExactlyOnceWith('/', { replaceUrl: true });
  });
});
