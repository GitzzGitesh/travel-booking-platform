import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { DOCUMENT } from '@angular/common';
import { PLATFORM_ID } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import {
  CustomerSession,
  DEVELOPMENT_BUILD,
  customerApiInterceptor,
  developmentCustomerAccount,
  safeReturnUrl,
} from './customer-session';

describe('CustomerSession', () => {
  let http: HttpTestingController;

  function setUp(platform = 'browser') {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([customerApiInterceptor])),
        provideHttpClientTesting(),
        { provide: PLATFORM_ID, useValue: platform },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    return TestBed.inject(CustomerSession);
  }

  const hint = (present: boolean) =>
    (document.cookie = present
      ? 'tb-customer-hint=1; Path=/'
      : 'tb-customer-hint=; Path=/; Max-Age=0');

  beforeEach(() => hint(true));

  afterEach(() => {
    http.verify();
    hint(false);
  });

  it('asks nothing when no session was hinted: an anonymous visitor makes no request', async () => {
    hint(false);
    const session = setUp();
    await session.load();
    http.expectNone('/api/v1/session');
    expect(session.state()).toEqual({ kind: 'signed-out' });
  });

  it('is signed in when the server reports a session, and signs out through the server', async () => {
    const session = setUp();
    const loaded = session.load();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await loaded;
    expect(session.state()).toEqual({ kind: 'signed-in', customerId: 'cust-1' });

    const signedOut = session.signOut();
    const request = http.expectOne('/api/v1/session/sign-out');
    expect(request.request.headers.get('X-TB-Customer-Csrf')).toBe('1');
    request.flush(null, { status: 204, statusText: 'No Content' });
    // No tenant: nothing more to end (ADR 0052), and the page stays.
    (await vi.waitFor(() => http.expectOne('/api/v1/session/sign-in-options'))).flush({
      available: false,
    });
    await signedOut;
    expect(session.signedIn()).toBe(false);
    expect(session.state()).toEqual({ kind: 'signed-out' }); // on purpose, not "expired"
  });

  it('is signed out on a 401, and never asks during the server-side render', async () => {
    const session = setUp();
    const loaded = session.load();
    http.expectOne('/api/v1/session').flush(null, { status: 401, statusText: 'Unauthorized' });
    await loaded;
    expect(session.state()).toEqual({ kind: 'signed-out' });
    expect(document.cookie).not.toContain('tb-customer-hint=1'); // the stale hint is dropped

    TestBed.resetTestingModule();
    const server = setUp('server');
    await server.load();
    http.expectNone('/api/v1/session');
    expect(server.signedIn()).toBe(false);
  });

  it('is unavailable, not signed out, when the server cannot answer, and asks again next time (F-155)', async () => {
    const session = setUp();
    const loaded = session.load();
    http.expectOne('/api/v1/session').flush(null, { status: 429, statusText: 'x' });
    await loaded;
    expect(session.state()).toEqual({ kind: 'unavailable' });
    expect(document.cookie).toContain('tb-customer-hint=1');

    const again = session.load();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await again;
    expect(session.signedIn()).toBe(true);
  });

  it('adds the CSRF header to unsafe customer API calls only, and ends the session on a 401', async () => {
    const session = setUp();
    const client = TestBed.inject(HttpClient);
    const loaded = session.load();
    http.expectOne('/api/v1/session').flush({ customerId: 'cust-1' });
    await loaded;

    void firstValueFrom(client.get('/api/v1/customers/me'));
    expect(http.expectOne('/api/v1/customers/me').request.headers.has('X-TB-Customer-Csrf')).toBe(
      false,
    );
    const failed = firstValueFrom(client.post('/api/v1/flights/selected-offers', {})).catch(
      () => null,
    );
    const unsafe = http.expectOne('/api/v1/flights/selected-offers');
    expect(unsafe.request.headers.get('X-TB-Customer-Csrf')).toBe('1');
    unsafe.flush(null, { status: 401, statusText: 'Unauthorized' });
    await failed;
    expect(session.signedIn()).toBe(false);
    // F-130: the session ended mid-page, so the site notice says so; the stale hint goes.
    expect(session.state()).toEqual({ kind: 'signed-out', reason: 'expired' });
    expect(document.cookie).not.toContain('tb-customer-hint=1');

    void firstValueFrom(client.post('/elsewhere', {}));
    expect(http.expectOne('/elsewhere').request.headers.has('X-TB-Customer-Csrf')).toBe(false);
  });

  it('starts the sign-in on the server, returning to the page, or the sign-up with prompt=create', () => {
    const session = setUp();
    expect(session.signInUrl('/?from=LHR')).toBe(
      '/api/v1/session/sign-in?returnUrl=%2F%3Ffrom%3DLHR',
    );
    expect(session.signInUrl('/trips', 'sign-up')).toBe(
      '/api/v1/session/sign-in?returnUrl=%2Ftrips&mode=sign-up',
    );
  });

  it('opens the sign-in page with a safe return path, never the sign-in page itself', () => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    const session = setUp();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    session.openSignIn('/trips?tab=past');
    session.openSignIn('/sign-in?returnUrl=%2Ftrips');
    session.openSignIn('/');

    expect(navigate.mock.calls).toEqual([
      [['/sign-in'], { queryParams: { returnUrl: '/trips?tab=past' } }],
      [['/sign-in'], { queryParams: {} }],
      [['/sign-in'], { queryParams: {} }],
    ]);
  });

  it('returns to local paths only (F-133), and never loops back to the sign-in page', () => {
    for (const local of ['/', '/trips?tab=past', '/booking/1/itinerary#top', '/signing']) {
      expect(safeReturnUrl(local), local).toBe(local);
    }
    for (const foreign of [
      null,
      undefined,
      '',
      'trips',
      '//evil.example',
      '/\\evil.example',
      '/a\\b',
      'https://evil.example/',
      'javascript:alert(1)',
      '/a\r\nb',
      '/caf\u00e9',
      '/sign-in',
      '/sign-in?returnUrl=%2F',
      '/SIGN-IN/',
      '/' + 'a'.repeat(2048),
    ]) {
      expect(safeReturnUrl(foreign), String(foreign)).toBe('/');
    }
  });

  describe('signing out with a tenant (ADR 0052)', () => {
    function withPage() {
      const assign = vi.fn();
      TestBed.configureTestingModule({
        providers: [
          provideHttpClient(withInterceptors([customerApiInterceptor])),
          provideHttpClientTesting(),
          { provide: PLATFORM_ID, useValue: 'browser' },
          { provide: DOCUMENT, useValue: { cookie: '', location: { assign } } },
          { provide: DEVELOPMENT_BUILD, useValue: false },
        ],
      });
      http = TestBed.inject(HttpTestingController);
      return { session: TestBed.inject(CustomerSession), assign };
    }

    it('ends the local session, then continues at the tenant', async () => {
      const { session, assign } = withPage();

      const signedOut = session.signOut();
      http
        .expectOne('/api/v1/session/sign-out')
        .flush(null, { status: 204, statusText: 'No Content' });
      (await vi.waitFor(() => http.expectOne('/api/v1/session/sign-in-options'))).flush({
        available: true,
      });
      await signedOut;

      expect(session.signedIn()).toBe(false);
      expect(assign).toHaveBeenCalledExactlyOnceWith('/api/v1/session/end-session');
    });

    it('is still signed out here when the server or the tenant step cannot be reached (F-134)', async () => {
      const { session, assign } = withPage();

      const signedOut = session.signOut();
      http.expectOne('/api/v1/session/sign-out').error(new ProgressEvent('offline'));
      (await vi.waitFor(() => http.expectOne('/api/v1/session/sign-in-options'))).error(
        new ProgressEvent('offline'),
      );
      await signedOut;

      expect(session.state()).toEqual({ kind: 'signed-out' });
      expect(assign).not.toHaveBeenCalled();
    });
  });

  describe('in a development build (tests run in dev mode)', () => {
    function withPage() {
      const assign = vi.fn();
      TestBed.configureTestingModule({
        providers: [
          provideHttpClient(withInterceptors([customerApiInterceptor])),
          provideHttpClientTesting(),
          { provide: PLATFORM_ID, useValue: 'browser' },
          { provide: DOCUMENT, useValue: { cookie: '', location: { assign } } },
        ],
      });
      http = TestBed.inject(HttpTestingController);
      return { session: TestBed.inject(CustomerSession), assign };
    }

    it('signs in as the local test customer through the Api, then returns to the page', async () => {
      const { session, assign } = withPage();

      const signingIn = session.signIn('/trips');
      const request = http.expectOne('/api/v1/session/development-sign-in');
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual({ objectId: developmentCustomerAccount });
      expect(request.request.headers.get('X-TB-Customer-Csrf')).toBe('1');
      request.flush(null, { status: 204, statusText: 'No Content' });
      await signingIn;

      expect(assign).toHaveBeenCalledWith('/trips');
    });

    it("uses the tenant's sign-in when the Api does not offer the stand-in", async () => {
      const { session, assign } = withPage();

      const signingIn = session.signIn('/trips');
      http
        .expectOne('/api/v1/session/development-sign-in')
        .flush(null, { status: 404, statusText: 'Not Found' });
      await signingIn;

      expect(assign).toHaveBeenCalledWith('/api/v1/session/sign-in?returnUrl=%2Ftrips');
    });
  });
});
