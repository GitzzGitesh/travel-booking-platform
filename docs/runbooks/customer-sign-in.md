# Customer sign-in (Entra External ID)

**Alert:** `CustomerSessionRefused` with reason `sign-in-failed` above its usual rate; `CustomerEndSessionUnavailable`; customers report that sign-in is "not available"
**Severity:** P2 (no customer can sign in, so nobody can book)  **Owner:** Platform engineering, with the tenant administrator
**Customer impact:** the sign-in page says sign-in is not available (no tenant configured), or sign-in returns to `/sign-in?error=failed`. A failed tenant sign-out still signs the customer out of our site.

Background: [ADR 0028](../adr/0028-customer-web-session-bff.md) (the session), [ADR 0052](../adr/0052-customer-sign-in-page-sign-up-and-federated-sign-out.md) (sign-in page, sign-up, federated sign-out), `docs/architecture/security.md`. Provisioning the tenant is an owner action; nothing here is done from a Claude session or development tooling (no production access).

## Set up the tenant (once per environment)

1. **App registration** in the customer tenant (Entra External ID), a confidential web client:
   - Redirect URI: `https://<site origin>/api/v1/session/callback`.
   - Front-channel logout URL / post-logout redirect URI: `https://<site origin>/api/v1/session/signed-out`.
   - A client secret (or certificate), kept in Key Vault only, with an expiry date in the rotation calendar.
   - Token configuration: the ID token only; no extra claims are needed (the session keeps the issuer and object id).
2. **User flow:** sign-up and sign-in in one flow, linked to the app. Sign-up opens with `prompt=create`, so no second flow is needed. The method (email one-time code or password) and any social providers are the client's choice (Q28, CQ-3); collect no attributes beyond the email (the display name is entered on our account page).
3. **Settings,** in Key Vault (names use `--` for `:`), never in `appsettings*.json`:

   | Key Vault secret | Value |
   |---|---|
   | `Authentication--Customers--Authority` | The tenant's own authority, `https://<tenant>.ciamlogin.com/<tenant id>/v2.0` (never `common`, `organizations` or `consumers`) |
   | `Authentication--Customers--Audience` | The Api's application id URI (bearer tokens) |
   | `Authentication--Customers--RequiredScope` | The Api's scope (bearer tokens) |
   | `Authentication--CustomerSession--Authority` | Exactly the same as `Authentication--Customers--Authority` (startup refuses anything else) |
   | `Authentication--CustomerSession--ClientId` | The app registration's client id |
   | `Authentication--CustomerSession--ClientSecret` | The client secret |

   Locally, the same keys go in user-secrets (`Authentication:CustomerSession:Authority`, …). `Authentication:CustomerSession:DevelopmentSignIn` is for Development only; startup refuses it elsewhere.
4. **Data Protection key ring:** the session cookie is protected with ASP.NET Data Protection. Every Api instance must share one key ring (blob storage protected by Key Vault, with the hosting story, Q2). Until then a restart or a second instance signs customers out.
5. **Origin:** customer-web and the Api share one origin (one ingress), so the cookie and the `/api` routes are same-site.

## Staging smoke test (after every tenant or setting change)

1. `GET https://<staging origin>/api/v1/session/sign-in-options` returns `{"available":true}`.
2. Open `/sign-in?returnUrl=%2Ftrips`, choose **Create account**: the tenant opens on its sign-up screen. Create a synthetic test account (no real person's details).
3. After the code or password step you land on `/trips`, signed in (the header shows **Account**).
4. **Account → Sign out:** the tenant's sign-out page opens, then `/?signed-out=1` with "You are signed out." Choosing **Sign in** again asks for the account (the tenant session ended).
5. Open `/sign-in`, choose **Sign in**, then cancel at the tenant: you land on `/sign-in?error=cancelled…` with "Sign-in was cancelled."
6. `GET /api/v1/session/sign-in?returnUrl=//evil.example` and complete sign-in: you land on `/`, never on another site.

## Diagnose

1. **"Sign-in is not available right now"** on the sign-in page: `sign-in-options` says `available: false`, so the Api has no `Authentication:CustomerSession:Authority`. Check the Key Vault secrets and the Api's managed identity access to them; the Api logs an options validation error at startup when a value is half-set.
2. **`CustomerSessionRefused (sign-in-failed)`** spikes: the tenant returned an error, or the state or correlation cookie was lost.
   - Lost correlation cookies: the browser came back on another host name than it left from (check the redirect URI), or the site is not on HTTPS.
   - `sign-in-not-a-customer-account` or `sign-in-reserved-claim` just before it: the account is refused by design (an app-only identity, or a token carrying our reserved claim).
   - A tenant error: check the tenant's sign-in logs for the time and trace id in the log line.
3. **`CustomerEndSessionUnavailable`:** the tenant's metadata could not be read or has no `end_session_endpoint`. Customers were still signed out of our site. Check the authority URL and the tenant's availability.
4. **Customers signed out unexpectedly:** an idle session ends after 60 minutes, and any session after 12 hours (ADR 0028). Several Api instances without a shared Data Protection key ring also sign customers out (step 4 above).

## Resolve

- Fix the setting or the app registration, then rerun the Staging smoke test.
- Rotate the client secret: add the new secret in the app registration, update `Authentication--CustomerSession--ClientSecret`, restart the Api, run the smoke test, then delete the old secret.
