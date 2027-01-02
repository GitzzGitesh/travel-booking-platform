import { DOCUMENT, isPlatformBrowser } from '@angular/common';
import { HttpClient, HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import {
  Injectable,
  InjectionToken,
  PLATFORM_ID,
  computed,
  inject,
  isDevMode,
  signal,
} from '@angular/core';
import { Router } from '@angular/router';
import {
  Api,
  type CustomerSignInOptionsResponse,
  getCustomerSession,
  getCustomerSignInOptions,
  signOutCustomer,
} from '@travel-booking/api-client';
import { firstValueFrom, tap } from 'rxjs';

// False in a production build, when the code is compiled: what it guards is not in the bundle at all.
declare const ngDevMode: boolean | undefined;

/** Whether a customer is signed in, and as whom (our internal customer id, never the identity provider's subject). */
export type CustomerSessionState =
  | { kind: 'loading' }
  | { kind: 'signed-out'; reason?: 'expired' }
  | { kind: 'signed-in'; customerId: string }
  | { kind: 'unavailable' };

/** The API's sign-in route (ADR 0028): the server runs the sign-in and sets an HttpOnly session cookie. */
export const signInPath = '/api/v1/session/sign-in';

/** The API's federated sign-out (ADR 0052): ends the local session, then the tenant's, and returns to `/?signed-out=1`. */
export const endSessionPath = '/api/v1/session/end-session';

/** customer-web's own sign-in page (ADR 0052): every sign-in starts there. */
export const signInPage = '/sign-in';

/** Sign in to an existing account, or create one (the tenant's `prompt=create`, ADR 0052). */
export type SignInMode = 'sign-in' | 'sign-up';

/** As the server's `IsLocal` (ADR 0028), the longest return path accepted. */
const maxReturnUrlLength = 2048;

/**
 * A return path that is safe to go to after sign-in: a path on this site (never `//host`, `/\host` or a control
 * character, as the server checks too), and never the sign-in page itself (no loop). Anything else is `/`.
 */
export function safeReturnUrl(value: string | null | undefined): string {
  if (
    !value ||
    value.length > maxReturnUrlLength ||
    value[0] !== '/' ||
    value[1] === '/' ||
    value[1] === '\\' ||
    [...value].some((c) => c <= ' ' || c > '~' || c === '\\') ||
    /^\/sign-in(?:[/?#]|$)/i.test(value)
  ) {
    return '/';
  }
  return value;
}

/** Set by the server beside the HttpOnly session (ADR 0028): a session may exist. No credential. */
export const hintCookie = 'tb-customer-hint';

/**
 * The local test customer (ADR 0028, Development only): a fixed synthetic account, so the same internal customer (and
 * their trips) comes back after every local sign-in. Never a real account; the Api accepts it only in Development
 * with `Authentication:CustomerSession:DevelopmentSignIn` = `true`.
 */
export const developmentCustomerAccount =
  typeof ngDevMode === 'undefined' || ngDevMode ? '0c0de000-0000-4000-8000-00000000c001' : '';

/** Whether this build may use the Development stand-in: a development build (`ng serve`) only, never a production build. */
export const DEVELOPMENT_BUILD = new InjectionToken<boolean>('customer-web development build', {
  providedIn: 'root',
  factory: () => isDevMode(),
});

/** Required by the server on unsafe requests made with the session cookie (ADR 0028). */
export const csrfHeader = 'X-TB-Customer-Csrf';

/**
 * The signed-in customer, as the server reports it (ADR 0028; Q8: sign-in is required before booking). The browser
 * never holds a token: the session is an HttpOnly cookie. Signed-in pages render in the browser (ADR 0009), so the
 * server-side render never asks for the session and always shows the signed-out page first.
 */
@Injectable({ providedIn: 'root' })
export class CustomerSession {
  private readonly api = inject(Api);
  private readonly browser = isPlatformBrowser(inject(PLATFORM_ID));
  private readonly document = inject(DOCUMENT);
  private readonly http = inject(HttpClient);
  private readonly developmentBuild = inject(DEVELOPMENT_BUILD);
  private readonly router = inject(Router);
  private readonly current = signal<CustomerSessionState>({ kind: 'loading' });
  private loading: Promise<void> | null = null;
  private signInOptions: Promise<CustomerSignInOptionsResponse> | null = null;

  readonly state = this.current.asReadonly();

  readonly signedIn = computed(() => this.current().kind === 'signed-in');

  /**
   * Loads the session once (in the browser only, and only when the server's hint says one may exist: an anonymous
   * visitor makes no request); later calls reuse the first answer.
   */
  load(): Promise<void> {
    if (!this.loading) {
      if (!this.browser) {
        this.loading = Promise.resolve();
      } else if (this.hinted()) {
        this.loading = this.fetch();
      } else {
        this.current.set({ kind: 'signed-out' });
        this.loading = Promise.resolve();
      }
    }
    return this.loading;
  }

  /** The URL that starts the sign-in, returning to this path afterwards (the server accepts local paths only). */
  signInUrl(returnUrl: string, mode: SignInMode = 'sign-in'): string {
    const url = `${signInPath}?returnUrl=${encodeURIComponent(returnUrl)}`;
    return mode === 'sign-up' ? `${url}&mode=sign-up` : url;
  }

  /** Every "Sign in" button: opens the sign-in page (ADR 0052), which returns to `returnUrl` afterwards. */
  openSignIn(returnUrl: string): void {
    const target = safeReturnUrl(returnUrl);
    void this.router.navigate([signInPage], {
      queryParams: target === '/' ? {} : { returnUrl: target },
    });
  }

  /**
   * Signs in (or creates an account) and comes back to `returnUrl`: with the customer tenant (the server's sign-in),
   * or, in a development build only, with the Api's Development stand-in as the local test customer when the Api
   * offers it (the stand-in has no "create account": it signs in either way).
   */
  async signIn(returnUrl: string, mode: SignInMode = 'sign-in'): Promise<void> {
    if (this.developmentBuild && (await this.developmentSignIn())) {
      this.document.location.assign(returnUrl);
      return;
    }
    this.document.location.assign(this.signInUrl(returnUrl, mode));
  }

  /**
   * What the sign-in page may offer (ADR 0052): whether the tenant is configured, and whether sign-out continues
   * there. Asked once; a failed answer is not kept, so the next call asks again.
   */
  options(): Promise<CustomerSignInOptionsResponse> {
    if (!this.signInOptions) {
      const asked = this.api.invoke(getCustomerSignInOptions);
      this.signInOptions = asked;
      asked.catch(() => {
        if (this.signInOptions === asked) {
          this.signInOptions = null;
        }
      });
    }
    return this.signInOptions;
  }

  // Development builds only: the Api maps this endpoint only in Development with its setting (404 otherwise), and the
  // CSRF header comes from the interceptor. Any failure falls back to the tenant's sign-in.
  private async developmentSignIn(): Promise<boolean> {
    if (!(typeof ngDevMode === 'undefined' || ngDevMode)) {
      return false;
    }
    try {
      await firstValueFrom(
        this.http.post('/api/v1/session/development-sign-in', {
          objectId: developmentCustomerAccount,
        }),
      );
      return true;
    } catch {
      return false;
    }
  }

  /**
   * Signs out here first, whatever happens next (ADR 0052), then at the customer tenant when it is configured. If the
   * tenant's step cannot be reached, the customer is still signed out here.
   */
  async signOut(): Promise<void> {
    try {
      await this.api.invoke(signOutCustomer);
    } catch {
      // Already refused or unreachable: the local state is signed out below either way.
    } finally {
      this.markSignedOut();
    }
    let federated = false;
    try {
      federated = (await this.options()).available;
    } catch {
      federated = false;
    }
    if (federated) {
      this.document.location.assign(endSessionPath);
    }
  }

  /** Signed out on purpose (sign-out): show the signed-out page state. */
  markSignedOut(): void {
    this.current.set({ kind: 'signed-out' });
    this.loading = Promise.resolve();
  }

  /**
   * The server refused the signed-in session mid-page (expired, or ended elsewhere): the page stays where it is and
   * the site notice offers to sign in again (F-130). The stale hint goes, so the next page asks nothing.
   */
  markExpired(): void {
    this.dropHint();
    this.current.set({ kind: 'signed-out', reason: 'expired' });
    this.loading = Promise.resolve();
  }

  private hinted(): boolean {
    return this.document.cookie.split('; ').includes(`${hintCookie}=1`);
  }

  private async fetch(): Promise<void> {
    try {
      const session = await this.api.invoke(getCustomerSession);
      this.current.set({ kind: 'signed-in', customerId: session.customerId });
    } catch (error) {
      const signedOut = error instanceof HttpErrorResponse && error.status === 401;
      if (signedOut) {
        // The session ended (expired): drop the stale hint, so the next page asks nothing.
        this.dropHint();
      }
      this.current.set(signedOut ? { kind: 'signed-out' } : { kind: 'unavailable' });
      if (!signedOut) {
        this.loading = null; // not an answer: the next page, or a retry, asks again
      }
    }
  }

  private dropHint(): void {
    this.document.cookie = `${hintCookie}=; Path=/; Max-Age=0; Secure; SameSite=Lax`;
  }
}

/**
 * Customer API calls (ADR 0028): unsafe requests carry the CSRF header the server requires with the session cookie,
 * and a 401 from a signed-in customer call means the session ended mid-page (F-130).
 */
export const customerApiInterceptor: HttpInterceptorFn = (request, next) => {
  const session = inject(CustomerSession);
  // Relative URLs: the client's rootUrl is '' (same origin).
  const customerApi = request.url.startsWith('/api/v1/');
  const unsafe = !['GET', 'HEAD', 'OPTIONS'].includes(request.method);
  const sent =
    customerApi && unsafe ? request.clone({ setHeaders: { [csrfHeader]: '1' } }) : request;
  return next(sent).pipe(
    tap({
      error: (error: unknown) => {
        if (
          customerApi &&
          session.signedIn() &&
          error instanceof HttpErrorResponse &&
          error.status === 401
        ) {
          session.markExpired();
        }
      },
    }),
  );
};
