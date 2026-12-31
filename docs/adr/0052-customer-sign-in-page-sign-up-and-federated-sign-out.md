# 0052. Customer sign-in page, sign-up prompt and federated sign-out

- **Status:** Accepted (2026-12-31, Claude, delegated: the customer-site plan's defaults, §2.1). Supersedes [0028](0028-customer-web-session-bff.md) §5 (session endpoints), §6 (the failure return path) and its consequence "sign-out removes the browser's cookie only". The rest of 0028 is unchanged. The user flow details wait for the client (Q28, CQ-3).
- **Date:** 2026-12-31
- **Deciders:** Product owner (delegated defaults, customer-site plan approved for delivery)
- **Related:**
  - [0028](0028-customer-web-session-bff.md) (the customer-web BFF), [0023](0023-admin-web-staff-session-bff.md) (the staff pattern), [0008](0008-identity-and-permissions.md), [0009](0009-frontend-applications-and-rendering.md).
  - `docs/product/customer-site-plan.md` chunk C2; backlog CUS-11; failure scenarios F-130 to F-134; open question Q28 (CQ-3); runbook `customer-sign-in.md`.

## Context

customer-web had no sign-in page: every "Sign in" button sent the browser straight to `GET /api/v1/session/sign-in`. A customer could not choose to create an account, and a cancel or failure at the tenant came back to `/?sign-in=failed`, which nothing read. Sign-out removed our cookie only, so the customer stayed signed in at the tenant and the next "Sign in" came back without a prompt. When a session ended mid-page (idle timeout), the page simply turned signed-out without saying why.

## Decision

1. **A sign-in page in customer-web, `/sign-in?returnUrl=`** (client-rendered, `noindex`). Every sign-in button goes there. It offers **Sign in** and **Create account**, shows a message for `error=cancelled`, `failed` and `unavailable` (any other value is ignored, never shown), and returns only to a local path that is not `/sign-in` itself (no loop); anything else returns to `/`. A signed-in visitor goes straight to the return path.
2. **Sign-up is the same user flow with `prompt=create`.** `GET /session/sign-in` takes `mode=sign-in|sign-up` (sign-in by default; any other value is 400 `invalid-request`, with or without a tenant). Sign-up sends `prompt=create` on the authorization request only (`OpenIdConnectChallengeProperties.Prompt`; it is not kept in the state). The scope stays `openid` only (ADR 0028). The 503 `customer-sign-in-unavailable` contract is unchanged.
3. **The return path from the tenant:**
   - `error=access_denied` (the customer cancelled) is handled by the handler's `OnAccessDenied` and redirects to `/sign-in?error=cancelled&returnUrl=…`. It is not a security event.
   - Any other remote failure (`OnRemoteFailure`: a tenant error, a bad state or correlation, an account we refuse) redirects to `/sign-in?error=failed&returnUrl=…` and logs `CustomerSessionRefused (sign-in-failed)` (reason code only).
   - The return path is validated again on both (a local path, otherwise `/`), as on sign-in.
4. **`GET /session/sign-in-options`** (anonymous, rate limited with the `/api/v1` group, like sign-in): `{ available }`, true when the tenant is configured (sign-in can start, and sign-out continues at the tenant). It says nothing about any customer. The page disables its buttons when sign-in is unavailable (a development build keeps them for the Development stand-in).
5. **Federated sign-out, `GET /session/end-session`** (anonymous: a top-level navigation):
   - It clears the session cookie (and the hint) first, always.
   - With a tenant it starts OpenID Connect sign-out at the tenant's `end_session_endpoint`; the tenant returns to `/api/v1/session/signed-out` (`SignedOutCallbackPath`), which goes to `/?signed-out=1`.
   - Without a tenant it redirects to `/?signed-out=1` (nothing is logged). When the tenant step cannot start (no `end_session_endpoint`, metadata unreachable), it redirects there too and logs `CustomerEndSessionUnavailable` (the exception type and trace only). The local session is already gone either way.
   - No `id_token_hint` is sent (no tokens are kept, ADR 0028), so the tenant may show an account picker.
   - customer-web signs out with `POST /session/sign-out` first (unchanged), then navigates to `end-session` when `available` is true. A failure of either step still leaves the customer signed out here.
6. **Session expiry mid-page:** when a signed-in call gets 401, customer-web's session state becomes `signed-out` with `reason: 'expired'`. The page stays where it is, and a site notice says "Your session ended. Sign in again." with a link to the sign-in page that returns to the same page. `/?signed-out=1` shows "You are signed out."
7. **Header:** a "Sign in" link when signed out; when signed in, an "Account" disclosure (a button with `aria-expanded` and `aria-controls`) with My trips, Account and Sign out. Escape closes it and returns focus to its button; Tab out of it or a click outside closes it.

## Consequences

**Positive**
- Each sign-in failure has a clear message on one page, and the customer comes back to where they were.
- Signing out ends the tenant session too, when the tenant supports it, so a shared computer is not left signed in at the tenant.
- No new project, package or cloud service.

**Negative / trade-offs**
- `end-session` is a GET, so another site can sign a customer out (logout CSRF). It can only end a session, never start one, so this is accepted.
- A copied session cookie still stays valid until it expires (no server-side revocation), as in ADR 0023.
- Without `id_token_hint` the tenant may ask which account to sign out.

**Follow-ups (external)**
- The tenant's app registration: redirect URI `/api/v1/session/callback`, front-channel or post-logout redirect URI `/api/v1/session/signed-out` (runbook `customer-sign-in.md`).
- The user flow (email one-time code or password, social providers: Q28) and a Staging smoke test once the tenant exists.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| Keep redirecting straight to the Api's sign-in | No "create account" choice and nowhere to show a cancel or failure |
| `OnMessageReceived` for `access_denied` (as first planned) | The state is not yet read there, so the return path is unknown; `OnAccessDenied` is the handler's own hook for it, with the properties |
| A separate sign-up user flow | A second flow to configure and keep in step; `prompt=create` opens the same flow on sign-up |
| Sign-out by POST only (as before) | Leaves the tenant session signed in |
