# Ahlan Trips: code audit

**Date:** 2027-01-02. **Code:** `main` at `30848c5`. **Scope:** frontend, backend, tests and CI. No code was changed.

**Status:** batch 1 (S-8, S-13, R-4, F-11 formatting check, T-3, T-6, T-8) is done in the pull request that adds this report. Batch 2 (S-1, S-4, S-12, R-3, P-1, P-5) is done too (ADR 0059). Batch 3 (R-2, T-2) is done too (Q36). Batch 4 (P-2, P-3, P-4, S-7) is done too (ADR 0060). Batch 5 (A-1 to A-4) is done too (`tools/README.md`). Batch 6 (F-2, F-5, F-6, F-9, S-10, and T-5's timeline and name check) is done too. The findings below describe the code before it.

## Summary

- **No Critical finding.** No secret in the code or bundles, no way found for one customer to read another's data, no known vulnerable package. Nothing is live yet.
- **Seven High findings, all to fix before launch.** The main ones: the customer site sends no security headers, sign-in keys are not kept, the API is switched off outside Development, and departed flights can be booked.
- **The code is in good shape for its age.** The refactoring findings are about large files and copied blocks, not broken behaviour.

| Area | High | Medium | Low |
|---|---|---|---|
| Security | 3 | 5 | 5 |
| Release readiness | 2 | 2 | 0 |
| Performance | 0 | 4 | 5 |
| Refactor | 0 | 4 | 7 |
| Tests | 2 | 3 | 3 |
| Automation | 0 | 2 | 2 |

**Severity:** Critical = exploitable or losing money now. High = must be fixed before launch. Medium = real cost or risk, can follow in order. Low = tidy-up.

**Effort** is Claude's working time including tests, without waiting for decisions: **S** up to 20 minutes, **M** 30 to 60 minutes, **L** 1 to 3 hours. These are estimates, not measurements.

Paths: `web/` = `src/frontend/projects/customer-web/src/`, `admin/` = `src/frontend/projects/admin-web/src/`, `api/` = `src/backend/`.

---

## 1. Security

### Findings

| ID | Severity | Finding and evidence | Where | Fix | Effort |
|---|---|---|---|---|---|
| S-1 | **High** | **The customer site sends no security headers.** I ran the built site: `/`, `/hotels` and `/sign-in` come back without CSP, `X-Frame-Options`, HSTS, `nosniff` or `Referrer-Policy`. Another site could put the booking page in a frame (clickjacking), and nothing limits injected scripts. Only the API has these headers | `web/server.ts:35-88`; compare `api/Hosts/Api/SecurityHeaders.cs` | Add the headers in the site's server. The pages hold inline scripts and styles, so the CSP needs hashes or nonces, and must allow Stripe. Add an E2E check | M |
| S-2 | **High** | **Sign-in keys are not stored.** No `PersistKeysTo…` or `SetApplicationName` exists. A restart signs everyone out, and with two servers, sign-in fails at random. Known in ADR 0023 and 0028, waiting for hosting | `api/Hosts/Api/Program.cs` (absent) | Keep the keys in shared storage, protected by Key Vault; refuse to start in production without it | M, after hosting (Q2) |
| S-3 | **High** | **Rate limits are kept in each server's memory and mostly count by address.** With more than one server, each has its own count. Until the proxy's address is configured, all visitors share one count | `api/Hosts/Api/ApiRateLimiting.cs:53-123`; `api/Hosts/Api/appsettings.json` (`KnownProxies` empty) | Set the proxy address at deployment, and choose a shared limiter or a limit at the edge (ADR 0011) | M, after hosting |
| S-4 | Medium | **Staff share the anonymous limit:** 60 requests a minute per address. An office behind one address can lock itself out | `api/Hosts/Api/Program.cs:175` | Limit signed-in staff by staff id; keep the address limit for sign-in | S |
| S-5 | Medium | **Signing out does not cancel a copied session cookie.** The session lives only in the cookie, so a stolen copy works until it expires: 60 minutes idle and 12 hours at most for customers, 30 minutes and 8 hours for staff. Roles are still re-read on every request | `api/Modules/Customers/Modules.Customers/CustomerSessions.cs:34-38`, `Endpoints/CustomerSessionEndpoints.cs:94`; `api/Modules/Access/Modules.Access/StaffSessions.cs:32-35` | Store a "signed out at" time per account and refuse older sessions. Needs an ADR | M |
| S-6 | Medium | **Names, dates of birth, email, phone, company details and frequent-flyer numbers are plain columns.** This is the recorded decision; only documents are encrypted by us | `api/Modules/Customers/Modules.Customers/Infrastructure/CustomersDbContext.cs:43-130` | Confirm database encryption at rest and restricted access at hosting; consider encrypting dates of birth | S to confirm, L to encrypt |
| S-7 | Medium | **Anonymous visitors can add rows for ever.** Each selected offer is saved, and nothing deletes expired ones (see P-3) | `api/Modules/Flights/Modules.Flights/FlightsModule.cs:107`, `api/Modules/Hotels/Modules.Hotels/HotelsModule.cs:78` | Cleanup job (P-3) | with P-3 |
| S-8 | Medium | **CI does not run `npm audit`.** NuGet advisories already fail the build, because warnings are errors. npm relies on Dependabot only | `.github/workflows/ci.yml` (Frontend job) | Add `npm audit --audit-level=high` for both npm projects | S |
| S-9 | Low | The staff search puts a traveller's surname in the web address (`?surname=`). Our telemetry hides query values by default, but a proxy's access log may not | `api/Modules/Orders/Modules.Orders/Endpoints/AdminOrderEndpoints.cs:78-81` | Make it a POST, or make sure the proxy drops query strings | S |
| S-10 | Low | The test sign-in address is present in the production bundles. It is unused there, and the server does not offer it outside Development | `web/app/customer-session.ts:170`, `admin/app/staff-session.ts:77` | Remove it from production builds | S |
| S-11 | Low | "No fallback policy" is a deliberate choice, guarded by a test in three environments. An endpoint added without the test run would be open | `api/Hosts/Api/Program.cs:106`, `tests/backend/Api.IntegrationTests/EndpointAuthorizationTests.cs:20` | Keep; CI runs it on every pull request | none |
| S-12 | Low | `/health` tells nothing about the database, and is not rate limited. See R-3 | `api/Hosts/Api/Program.cs:109,146` | With R-3 | S |
| S-13 | Low | `ref/` (6.1 MB of your images) is neither committed nor ignored, so a careless `git add .` would publish it | repository root | Add it to `.gitignore` | S |

### Checked, no problem found

| Question | Answer and evidence |
|---|---|
| Secrets in code or bundles | None. Pattern search of tracked files found only made-up test values (`StripePaymentProviderTests.cs:80,419,479,562`). The built bundles hold no key pattern. CI scans the whole Git history with gitleaks |
| `.env` committed | No, now or earlier in history. `.gitignore:2-5` covers it. I did not open any `.env` file |
| Login check on every endpoint | Yes. Each one declares a policy or is on a list of allowed anonymous routes (17, two of them only in Development) |
| Can user A see user B's data (IDOR) | Not found. Orders, travellers, saved travellers, cancellations, payments and selections compare the owner. Tests: `CustomerOrderEndpointTests.cs:150,169`, `OrderTravellerEndpointTests.cs:79`. An **anonymous** selection can be opened by whoever has its random id; it holds no personal data and cannot be ordered |
| SQL injection | None found. One raw SQL call, with parameters (`SqlMockPaymentLedger.cs:76`, mock only) |
| XSS | No `innerHTML`, `bypassSecurityTrust…` or `eval` in either app |
| CORS | Closed by default, exact addresses only, never with cookies (`ApiCors.cs`) |
| Passwords, OTP, login limits | We store no password and send no code: Microsoft Entra does both, so lockout and OTP limits are set there. **Not checkable here**: the tenant is not set up |
| Token and session expiry | Tokens: signature, issuer, audience and expiry checked, 2 minutes of tolerance (`CustomersModule.cs:110-128`). We issue no refresh token |
| Personal data in logs | None found in log messages |
| Passport storage | AES-256-GCM, one key per document, never returned by the API, each access recorded, destroyed 30 days after travel (`AesGcmDocumentProtector.cs`) |
| File uploads | There are none |
| Webhooks | Signature checked, 64 KB limit, duplicates ignored |
| Vulnerable packages | `npm audit`: 0 in both projects. `dotnet list package --vulnerable --include-transitive`: 0 in every project. No deprecated NuGet package |

---

## 2. Release readiness (found during the audit)

| ID | Severity | Finding and evidence | Where | Fix | Effort |
|---|---|---|---|---|---|
| R-1 | **High** | **The API has no customer or staff endpoints outside Development.** In Staging or Production only the webhook and `/health` exist. This is a deliberate safety gate | `api/Hosts/Api/Program.cs:161-183` | Open it once S-2, S-3, a real supplier and the hosting decision are done | S, last |
| R-2 | **High** | **A departed flight can be booked and paid, and a return can leave before the outbound lands.** Seen with mock data; our side has no check | Known issues KI-1 and KI-2, `docs/quality/known-issues.md` | Refuse both at search, selection and checkout. The minimum time before departure is a business choice | M |
| R-3 | Medium | **The health check always says "healthy",** even when the database is down | `api/Hosts/Api/Program.cs:109,146` | Separate "running" from "ready", with a database check | S |
| R-4 | Medium | **The site answers 400 to every page unless `NG_ALLOWED_HOSTS` is set.** I reproduced it. It is set only in the E2E configuration and described in no document | `src/frontend/angular.json:33`, `tests/e2e/playwright.config.ts:31` | Add it, with `PUBLIC_ORIGIN` and `AllowedHosts`, to a deployment runbook | S |

---

## 3. Performance

| ID | Severity | Finding and evidence | Where | Fix | Effort |
|---|---|---|---|---|---|
| P-1 | Medium | **Nothing is compressed by our server.** Asked for gzip, it sent the home page as 178 KB (29 KB zipped) and the main script as 415 KB (126 KB zipped) | `web/server.ts:57-69` | Compress at the hosting edge, or write compressed files at build time. A library needs your approval | S |
| P-2 | Medium | **My trips reads one row at a time.** Each booked item is a separate query, so 20 trips mean 20 or more queries, one after the other | `api/Modules/Orders/Modules.Orders/Application/CustomerOrderDetailsQuery.cs:33-47` | Add a "many at once" read to the Flights and Hotels contracts | M |
| P-3 | Medium | **Expired selections and processed messages are never deleted.** No cleanup exists except for personal data, so these tables only grow | `api/BuildingBlocks/Background/Persistence/BackgroundTables.cs`, Flights and Hotels selections | Hourly cleanup in small batches. The retention times need a decision; rows used by orders must stay | M |
| P-4 | Medium | **Each flight search uses two of 20 supplier calls a minute,** because the date prices count too. That is about 10 searches a minute per address, shared by everyone behind it | `web/app/flights/date-strip.ts:190-203`, `api/Modules/Flights/Modules.Flights/FlightsModule.cs:87-89` | Keep date prices in the cache for some minutes, with a limit of their own | M |
| P-5 | Low | Files without a version in their name are kept by browsers for a year: pictures, icons and fonts. A replaced picture stays old for returning visitors. `/index.html`, opened directly, is kept too | `web/server.ts:57-69` | A year for versioned files only, a day for the rest | S |
| P-6 | Low | Offer and destination pictures have one size (up to 192 KB) for all screens | `web/app/home/offers.ts:31-59`, `web/app/home/popular-routes.ts:74-77` | A smaller phone version with `srcset` | S |
| P-7 | Low | The booking page's code is 133 KB (36 KB zipped), the largest page | `web/app/booking/booking-page.ts` | Load the payment step when needed, with F-1 | with F-1 |
| P-8 | Low | The ticket-number search reads every ticketed item. Noted in the code as fine at pilot volume | `api/Modules/Orders/Modules.Orders/Infrastructure/SqlOrderStore.cs:332` | A table of tickets with an index | M |
| P-9 | Low | Loading an order takes at least five queries, as it checks that nothing changed meanwhile. It protects money flows, and pages that only show the order pay for it too | `api/Modules/Orders/Modules.Orders/Infrastructure/SqlOrderStore.cs:169-203` | A lighter read for display pages. Leave the payment path alone | M |

**Good already:** pages load on demand, and the first load (477 KB, about 120 KB zipped) is just within the 500 KB budget. The heroes have two sizes, other photos load late, and searches and airports are cached. The account page loads its parts in parallel. I found no other missing index in the query review; real query plans were not measured.

---

## 4. Refactor

| ID | Severity | Finding and evidence | Where | Fix | Effort |
|---|---|---|---|---|---|
| F-1 | Medium | **The booking page does too much:** 1,813 lines of code and 1,191 of template, covering travellers, payment, polling, cancellation and resuming | `web/app/booking/booking-page.ts`, `booking-page.html` | Split into travellers, payment and cancellation. Behaviour unchanged, in small steps | L |
| F-2 | Medium | **Flight and hotel search are partly copies:** a 45-line block, 34 template lines, and the same `isProblem`, `toErrorState` and `localToday` | `web/app/flights/flight-search-page.ts:260,768,778,819`; `web/app/hotels/hotel-search-page.ts:201,578,586,638` | Move them to `shared/`. No visible change | M |
| F-3 | Medium | **Promo codes and pricing rules repeat one screen** (768 and 697 lines): idempotency key, decide, withdraw, load | `admin/app/pricing/promo-codes.ts:501-727`, `admin/app/pricing/pricing-rules.ts:459-676` | One shared helper for proposals | M |
| F-4 | Medium | **`Order.cs` has 1,503 lines.** Its rules are tested, and it is the riskiest file to move | `api/Modules/Orders/Modules.Orders/Domain/Order.cs` | Split into partial files by topic, without changing logic | M |
| F-5 | Low | The "duplicate key" check is written 13 times | `SqlOrderStore.cs:15`, `SqlPaymentAttemptStore.cs:13`, `SqlPaymentNotificationStore.cs:10`, `CustomersDbContext.cs:165,240,264`, `AccessDbContext.cs:77`, `HotelsDbContext.cs:129`, `NotificationsDbContext.cs:48`, `SqlSelectedOfferStore.cs:11`, `BackgroundProcessing.cs:17`, `PricingDbContext.cs:221`, `SqlPromoCodeStore.cs:64` | One helper in BuildingBlocks | S |
| F-6 | Low | Reading the API's error type is done in several ways | `admin/app/shared/problems.ts:4`, `web/app/booking/trip-document.ts:11`, `web/app/account/profile-form.ts:244`, `web/app/account/marketing-preference.ts:135`, `web/app/booking/promo-code.ts` | One `shared/problems.ts` for customer-web | S |
| F-7 | Low | Staff lists repeat "load, load more, error" in several screens | `admin/app/orders/order-queue.ts:103,198-219`, `admin/app/orders/order-search.ts:295`, `admin/app/access/staff-access.ts:128-156`, `admin/app/operations/outbox-dead-letters.ts:187-230` and others | One small paging helper | M |
| F-8 | Low | `styles.css` has 2,772 lines, and some rules are copied, such as "visually hidden" (6 places) | `web/styles.css`; `web/app/app-pro.css:79`, `web/app/flights/date-strip.ts:152`, `flight-results.css:391`, `flight-search-page.css:338`, `admin/app/app.css:201` | Split by topic; use `.visually-hidden` | M |
| F-9 | Low | Unused: two fonts (`libre-caslon-display-latin*.woff2`) and the CSS classes `alert-success` and `on-night` in `web/styles.css`. `alert-success` is part of the shared design vocabulary, so check first | `src/frontend/projects/customer-web/public/fonts/` | Remove after a look | S |
| F-10 | Low | Two supplier adapters, Sabre and Travelport, are empty shells for paused work | `api/Integrations/Flights/Integrations.Flights.Sabre`, `…Travelport` | Your choice: keep or remove | S |
| F-11 | Low | CI does not check frontend formatting, and there is no linter. One file is off: `payment-detail.ts` | `admin/app/payments/payment-detail.ts`, `.github/workflows/ci.yml` | Add `prettier --check`. ESLint is a new dependency, so needs your approval | S |

**Good already:** I found no unused backend class, no unused import, no leftover TODO, and no unused package. Names are consistent. All API calls use the generated client, except the two test sign-ins (S-10).

---

## 5. Tests

**What exists:** 2,421 backend tests in the last full run (2,347 passed, 74 skipped), 322 customer-web and 96 admin-web unit tests, and 88 browser journeys. Percentage coverage is **not measured**, as no coverage tool is installed.

| Flow | Covered | Missing |
|---|---|---|
| Sign-in | Sessions, tokens, roles, expiry, cross-site protection | The real Microsoft sign-in (T-1) |
| Booking | Order, price change, sold out, duplicates, two at once, full browser journey | T-4 |
| Payment | Declined, timeout, duplicates, refunds, webhooks | Real gateway (T-1) |
| Traveller validation | Ages, names, passport rules, other customers' data | T-5 |

| ID | Severity | Finding | Where | Fix | Effort |
|---|---|---|---|---|---|
| T-1 | **High** | **The real suppliers and payment adapter are unproven:** 74 tests skip for lack of test accounts (Amadeus 27, Duffel 27, Stripe 20). Real customer and staff sign-in is untested too | `tests/backend/ProviderContracts` | Needs credentials from you | S each, then fixes |
| T-2 | **High** | **No browser journey for cancelling a booking, or for a refund proposed and approved by two staff.** Both are tested at API level only | `tests/e2e/specs/` | Two journeys | M |
| T-3 | Medium | No test states that a price sent by a client is ignored (F-04, "Planned"). The API takes no price when selecting or ordering | `docs/quality/failure-scenarios.md:33` | One API test | S |
| T-4 | Medium | A booking where only one of several items succeeds is only partly covered (F-17) | `docs/quality/failure-scenarios.md:50` | Add with multi-item orders | M |
| T-5 | Medium | Some customer screens have no unit test of their own: saved travellers (408 lines), profile form, marketing choice, date picker, name check, penalty timeline. Most are used in browser journeys or page tests | `web/app/account/`, `web/app/ui/date-range-picker.ts`, `web/app/booking/name-check.ts`, `web/app/flights/penalty-timeline.ts` | Add tests, timeline and name check first | M |
| T-6 | Low | F-62 (endpoint without a login rule) says "Planned", but its test exists | `docs/quality/failure-scenarios.md:111` | Correct the list | S |
| T-7 | Low | Browser journeys run in Chromium only, not Safari or Firefox | `tests/e2e/playwright.config.ts` | Add WebKit for the booking journey | S |
| T-8 | Low | The admin queue journey fails on a used local database, as it expects an empty list | `tests/e2e/specs/admin-web/operations.spec.ts:52` | Accept existing rows | S |

---

## 6. Automation

CI already builds, tests, scans for secrets, checks the API contract and runs CodeQL. These steps are still done by hand:

| ID | Severity | Repeated today | Proposal | Effort |
|---|---|---|---|---|
| A-1 | Medium | Before each pull request: review the diff, format, unit tests, builds, database tests in WSL, browser journeys | **`release-review` skill and script:** changed files and forbidden ones (`angular.json`, `.env`, `ref/`), secret scan, package audit, then tests in parallel parts, ending in one pass/fail table. It reports only and never merges | M |
| A-2 | Medium | Starting the database, API and both sites, with the right settings and order | **`start-local` and `stop-local` scripts,** with a free-memory check, as the site was stopped for lack of memory | M |
| A-3 | Low | Listing database updates for a release | A script that writes the reviewable SQL per module and leaves out the mock payment one | S |
| A-4 | Low | Walking pages at several widths with an accessibility check and pictures | Move the temporary scripts to `tests/e2e/tools` | S |

A-1 should extend the existing `production-review` skill, not replace it.

---

## 7. Fix order

Each batch is one pull request that can be undone by itself. The full test suite runs before each.

| Batch | Contents | Risk | Needs you |
|---|---|---|---|
| **1. Quick and safe** | S-8 npm audit, S-13 ignore `ref/`, T-3, T-6, T-8, F-11 formatting check, R-4 runbook | Very low | No |
| **2. Protect the site** | S-1 headers, P-1 compression, P-5 caching, R-3 health check, S-4 staff limit | Low to medium: a strict CSP can block scripts, so every journey is rerun | Only if a library is wanted |
| **3. Booking rules** | R-2 departed and impossible flights, T-2 two journeys | Medium | Minimum time before departure |
| **4. Data and speed** | P-2 My trips, P-3 and S-7 cleanup, P-4 date prices | Medium: the cleanup deletes rows | How long to keep expired selections |
| **5. Automation** | A-1 release review, A-2 start and stop, A-3, A-4 | Very low | No |
| **6. Small refactors** | F-2, F-5, F-6, F-9, S-10, T-5 | Low | No |
| **7. Large refactors** | F-1 booking page, F-3, F-4, F-7, F-8, P-7. One pull request each, after T-2 | Medium | No |
| **8. With hosting** | S-2 keys, S-3 limits, S-5 sign-out, S-6, S-9, T-1 credentials, then R-1 last | Medium to high | Hosting, supplier and gateway accounts |
| **Later** | P-6, P-8, P-9, F-10, T-4, T-7 | Low | F-10: keep or remove |

## 8. Limits of this audit

- It is a review by reading, searching and running the built site. It is not a penetration test.
- Not checked: Microsoft Entra settings, hosting, database encryption, real suppliers, and speed under load, as none of them exist yet.
- Test totals come from the last full run on 2027-01-02, before a documents-only change. CI passed again on that change.
- Duplicates and unused code were found with scripts, then sampled by eye. Check each one again before deleting.
