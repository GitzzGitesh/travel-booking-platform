# Customer site plan: account, sign-in, booking UX, trip documents, discovery and promo codes

- **Status:** Proposed (2026-12-31). Nothing in this plan is built yet unless marked "exists".
- **Inputs:** four solution designs (account, booking UX, trip documents, growth), `docs/product/ota-requirements-gap-backlog.md`, `docs/product/back-office-plan.md`, ADRs 0001–0041, `docs/quality/failure-scenarios.md` (to F-92) and `docs/requirements/open-questions.md` (to Q25).
- **Numbering.** The back-office plan reserves ADRs 0042–0050, failure rows F-93 to F-124 and open questions from Q26. This plan therefore uses:
  - ADRs **0051 to 0054**;
  - failure rows **F-125 to F-154**;
  - customer questions **CQ-1 to CQ-8**. Each gets the next free Q number when it is written to `docs/requirements/open-questions.md`.
- **Delivery.** One branch and one PR for the whole plan, built chunk by chunk. Each chunk is built, tested and reviewed before the next starts. Then a full E2E run, then the PR.

## Summary

1. Customers get an account page: profile, marketing preference and saved travellers. All of it lives in the Customers module (ADR 0051).
2. A real `/sign-in` page replaces the bare redirect. It handles create account, cancel, failure, an unavailable tenant, session expiry and federated sign-out (ADR 0052).
3. The booking page gets a +216 phone field, a country picker, a Latin-letters hint, a saved-traveller picker, profile prefill and a "What happens next" card. Airline names appear on the booking page, the itinerary and the email.
4. My trips gets product icons, status tones and honest empty tabs. Every customer page is E2E-checked at 360, 768 and 1440 px.
5. Confirmed bookings get a PDF e-ticket itinerary or hotel voucher. It is attached to the email, downloadable and resendable (ADR 0053, one new MIT library).
6. The home page gets indexable route landing pages, a sitemap, robots.txt and canonical tags. No prices or discounts are shown (Q17).
7. Staff can create promo codes with maker-checker, and customers can apply them at checkout. The discount is computed server-side and survives revalidation (ADR 0054).
8. No real supplier (Amadeus) or payment gateway work is in this plan. Everything runs on the mocks.

---

## 1. Scope

### 1.1 In scope

| Backlog | Item | Chunk |
|---|---|---|
| CUS-21 | Account and profile | C1 |
| CUS-29 | Notification preferences and marketing opt-in | C1 |
| CUS-22 | Saved travellers with consent | C1 (API, account page), C3 (picker) |
| CUS-11 | Real sign-in page, sign-up, failures, expiry, federated sign-out, tenant runbook | C2 |
| CUS-09 | +216 default, country picker, transliteration hint | C1 (shared phone field), C3 |
| CUS-15 | "What happens next" | C3 |
| CUS-04 follow-on | Airline names on the booking page, itinerary and email | C3 |
| CUS-17 | My trips gaps | C4 |
| CUS-28 | Responsive E2E at 360/768/1440 | C4 |
| CUS-16 | PDF itinerary and voucher, email attachment, customer resend and download | C5 |
| CUS-25 | Route landing pages, sitemap, robots, canonical | C6 |
| CUS-26 | Promo codes | C7 |

### 1.2 Out of scope

- French and Arabic, including RTL and FR/AR PDFs (CUS-02, backlog point 2).
- Amadeus and the real payment API.
- Staff resend (BO-6) and the staff view of marketing consent (BO-19). C5 and C1 stay compatible with both (§3).
- Account closure as a self-service flow (CQ-1). Tickets per passenger. An IATA Res. 722 ETR (CQ-5).
- Sending any marketing email.
- Provisioning the External ID tenant. That is an owner action, covered by the runbook in C2.
- A server-side "upcoming" filter on My trips. Airline logos.

---

## 2. Decided defaults and open questions

### 2.1 Defaults (Claude, delegated; recorded in the ADRs and the checklist)

| Topic | Default |
|---|---|
| Account data location | Customers module, schema `customers`, keyed by the pseudonymous customer id. No document fields on saved travellers, ever |
| Account data retention | Kept until the customer deletes it. Closure goes through Help |
| Saved travellers | At most 9 per customer. A soft limit: a parallel race can reach 10, which is harmless |
| Marketing email | Off by default. Opt-in is explicit, against a versioned wording (`*-draft1`). Withdrawal is always accepted. Service emails are always sent and have no toggle |
| Profile audit | Field names only, never values |
| Sign-up | `prompt=create` on the same user flow. Scope stays `openid` only (ADR 0028) |
| Federated sign-out | No `id_token_hint` (no tokens are kept), so Entra may show an account picker |
| Phone field | +216 preselected. Sent as E.164, so the server contract is unchanged |
| Nationality | No preselection, so no wrong passport data is submitted silently |
| Next steps | Generic airline check-in advice and a link to `/help` |
| PDF | Rendered on demand, never stored, English only. Confirmed items only. The voucher shows no price |
| Resend cap | 3 per order per rolling 24 hours |
| Issuer block | Configuration values, required outside Development |
| Public origin | `PUBLIC_ORIGIN` unset by default: no canonical, robots disallows everything, no sitemap |
| Landing pages | Facts only: no price, duration, airline or "cheapest" claim |
| Promo codes | None seeded. Commercial proposes, Finance approves. One code per order, no stacking. The discount applies to fare plus fee and may go below net cost (the approval is the control). A refunded order keeps its use. Per-customer limit 1 |

### 2.2 Open questions (code uses the default above until answered)

| # | Question | Who answers |
|---|---|---|
| CQ-1 | Account data retention: kept until deletion, or an inactivity purge? Is a self-service account closure needed? | Counsel |
| CQ-2 | Marketing and saved-traveller consent wording. Must a contact email be verified before any marketing send? Are minors allowed as saved travellers on the booker's consent (Q9 counsel item)? | Counsel |
| CQ-3 | External ID user flow: email OTP or password, social providers. May a display name be collected? | Client |
| CQ-4 | Check-in advice wording. Should next steps show a support phone or WhatsApp line? Should nationality default to Tunisia? | Product owner |
| CQ-5 | PDF content: issuer details (legal name, licence number, IATA code, address, phone, email). Is an IATA Res. 722 ETR needed? Should the voucher show a price? Which legal footer? | Product owner, Counsel |
| CQ-6 | Resend cap: is 3 per day right? | Product owner |
| CQ-7 | Public domain of the booking site (canonical, sitemap). Depends on Q2 | Product owner |
| CQ-8 | Promotion terms: below net cost allowed, stacking, use kept after refund, per-customer limit. Which real promotions exist (Q17)? | Product owner, Finance |

---

## 3. Shared contracts and decisions across chunks

| Contract | Built in | Used by |
|---|---|---|
| `GET/PUT/DELETE /api/v1/customers/me/profile` | C1 | C3 (booking contact prefill) |
| `GET /api/v1/customers/me/travellers`, `PUT/DELETE …/{travellerId}` | C1 | C3 (saved-traveller picker) |
| `src/app/shared/countries.ts` and `shared/phone-field.ts` (+216, E.164 join and split) | C1 | C1 profile form, C3 booking form |
| `/sign-in?returnUrl=` page and `CustomerSession.signIn(returnUrl, mode)` | C2 | Every sign-in caller (C1 account page, booking, itinerary, trips, search) |
| `FlightItinerarySegment.MarketingCarrierName` (Flights.Contracts), `FlightLegSegmentResponse.marketingCarrierName` | C3 | C5 PDF, the email template |
| Notice template version: 2 → 3 (C3, airline names) → 4 (C5, attachment line) | C3, C5 | Notifications |
| `ITripDocuments` (Orders.Contracts), `IOrderTravellers.GetNamesAsync` (Customers.Contracts) | C5 | Notifications send job |
| `TripDocumentsResendRequested` event, `RequestedBy` Customer or Staff | C5 | BO-6 reuses it for the staff resend |
| `customers.MarketingConsents` | C1 | BO-19 reads it through a Customers contract when a sender exists |
| `IPromoCodes.ReserveAsync` (Pricing.Contracts), `OrderPromoCodeRemoved`, `OrderBookingSettled.PromoRedemptionId` | C7 | Orders, the Pricing Worker handlers |

- **One contract regeneration per chunk** that changes it: C1, C2, C3, C5 and C7 (`UPDATE_OPENAPI_SNAPSHOT=1`, then `npm run generate:api-client`). Every change is additive. oasdiff must report none as breaking.
- **One booking-page pass.** All booking-page changes except the documents card (C5) and the promo code (C7) land in C3. That includes the profile prefill and the picker, which the account design had put in C1.
- **Removed as over-engineering:** a hotel city on My trips (not in the response), a second destination list for landing pages, a separate promo change table (terms are fixed after the proposal; retire and propose again), and a notice contract for marketing before a sender exists.

---

## 4. ADRs

| ADR | Title | Relation |
|---|---|---|
| 0051 | Customer account data: profile, saved travellers and marketing consent | Extends ADR 0020 §1: three tables, classification, retention, append-only consent with the wording version, saved travellers independent of order copies, audit with field names only |
| 0052 | Customer sign-in page, sign-up prompt and federated sign-out | Supersedes ADR 0028 §5 (session endpoints), §6 (failure return path) and the consequence "sign-out removes the browser's cookie only". The rest of 0028 is unchanged. 0028's status line points to 0052 |
| 0053 | Server-side trip documents with PDFsharp-MigraDoc | New dependency. QuestPDF rejected (revenue licence), a hand-written writer rejected (WinAnsi only), headless Chromium rejected (runtime). Orders owns rendering. English only. Arabic needs a new ADR. ADR 0024 is not superseded |
| 0054 | Promo codes in Pricing | Amends ADR 0015 (one more synchronous checkout command, `IPromoCodes.ReserveAsync`) and ADR 0038 §7 (price invariant and refund formula). Status-line notes on both |

**New dependency:** `PDFsharp-MigraDoc` 6.2.4 exactly (core build, managed code only; the last MIT release, 6.5.0 and later are AGPL-3.0-only, ADR 0053), referenced by `Modules.Orders` only, under a new "Documents" label in `Directory.Packages.props`. The Figtree TTF fonts (SIL OFL 1.1) and `OFL.txt` are embedded as resources. No other new library, project, host or cloud service.

---

## 5. Chunks, in delivery order

Sizes are in working days.

### C1. Account, profile, preferences and saved travellers (about 4.5 days)

- **Goal.** A signed-in customer manages their contact details, marketing preference and saved co-travellers on `/account`.
- **Backlog:** CUS-21, CUS-29, CUS-22 (API and account page), CUS-09 (shared phone field).
- **Backend (Customers module):**
  - Domain:
    - `CustomerProfile`: `For` and `Update`, with errors InvalidName, InvalidEmail and InvalidPhone.
    - `SavedTraveller`: names use the `TravellerDetails` rule. Date of birth is after 1900-01-01 and not in the future (`TimeProvider`). Gender is defined.
    - `MarketingConsentRecord`, append-only.
    - The email, phone and name rules move to an internal static `PersonalDataRules`, shared with `OrderTravellerSet`.
  - `Application/ConsentWordings.cs` holds versioned texts: `marketing-email-2026-12-draft1` and `saved-traveller-2026-12-draft1`. The server returns the text with its version.
  - Handlers:
    - profile query, save and erase;
    - `SetMarketingConsentHandler`: same state records nothing; an outdated version is `WordingOutdated`; opt-in without a contact email is `ContactEmailRequired`;
    - saved-traveller save and delete. The limit is checked in the handler.
  - Port `ICustomerAccountStore`, implemented in `CustomersDbContext`.
  - Every profile and traveller write appends an `AuditEntry` in the same save:
    - actions `customer.profile.updated|erased`, `customer.saved-traveller.saved|deleted`;
    - field names only, never values.
  - Endpoints under `/api/v1/customers/me`: `CustomerIdentity.Policy`, `RequireCustomerWriteLimit()`, the session CSRF header, tag "Account".

    | Endpoint | Answers |
    |---|---|
    | `GET /profile` | 200, with empty fields if no profile exists |
    | `PUT /profile` (`displayName?` 60, `contactEmail?` 254, `contactPhone?` 16, E.164) | 200, 400, 401, 409 `concurrency-conflict`, 429. All fields null erases |
    | `DELETE /profile` | 204, idempotent |
    | `GET /marketing-consent` | 200: `{ email: { optedIn, wordingVersion?, changedAt? }, wording: { version, text } }` |
    | `PUT /marketing-consent` (`optIn`, `wordingVersion`) | 200, 400, 409 `consent-wording-outdated`, 422 `contact-email-required`, 401, 429 |
    | `GET /travellers` | 200: newest first, at most 9, no document fields |
    | `PUT /travellers/{travellerId:guid}` (names, `dateOfBirth`, `gender`, `consentWordingVersion`) | 201 created, 200 updated (consent re-recorded), 400, 404 (another customer's id: never overwritten or disclosed), 409 `saved-traveller-limit` or `consent-wording-outdated`, 401, 429 |
    | `DELETE /travellers/{travellerId:guid}` | 204, or 404 when the id is not the caller's. Hard delete, audited |

  - Not idempotency-key commands: nothing here moves money or bookings. Profile and consent PUTs are naturally idempotent. The traveller PUT is an upsert by a client-generated id.
- **Frontend (customer-web):**
  - `account/account-page.ts`, route `account`: `RenderMode.Client`, noindex, title "Your account | Ahlan Trips".
  - Three sections:
    - `account/profile-form.ts`, using `shared/phone-field.ts`;
    - `account/marketing-preference.ts`: an unchecked box with the server wording and an explicit "Save preferences" button. Service emails are listed as "always sent". The 422 links to the profile form;
    - `account/saved-travellers.ts`: list, add and edit dialog (`ui/dialog`), delete with confirmation. The id comes from `crypto.randomUUID()` per dialog open and is reused on retry. The empty state explains the consent.
  - States: loading skeleton, signed-out (sign-in prompt), error with retry, empty, saved (live-region confirmation).
  - `shared/countries.ts`: ISO 3166-1 alpha-2, English name and dial code, Tunisia first, with `splitPhone` (longest dial-code match) and `joinPhone`. `shared/phone-field.ts`: a country-code select and a national number.
- **Migrations:** Customers `AddCustomerAccountData`:

  | Table | Columns and keys |
  |---|---|
  | `customers.Profiles` | PK `CustomerId`; `DisplayName`, `ContactEmail`, `ContactPhone`, `UpdatedAt`, `RowVersion` |
  | `customers.SavedTravellers` | PK `Id`; index `(CustomerId, CreatedAt)`; Gender CHECK; consent version and time; `RowVersion` |
  | `customers.MarketingConsents` | Identity PK; append-only; Channel CHECK `('Email')`; index `(CustomerId, Channel, Id)` |

- **ADRs:** 0051.
- **Failure scenarios:** F-125 to F-129.
- **Tests:**
  - Unit: the profile and saved-traveller validation; consent "same state records nothing"; `countries.spec.ts` (unique codes, longest dial code, Tunisia first).
  - API, in `CustomerAccountTests` (SqlApiFactory):
    - requires sign-in; no CSRF header ends the session;
    - `Customer_sees_only_own_profile`; cross-customer traveller PUT and DELETE are 404;
    - parallel PUT with the same id creates one row; the tenth traveller is 409;
    - outdated wording is 409 with nothing recorded; withdrawal is always accepted;
    - validation problems never echo values; the audit entry holds field names only; erase is idempotent; the response has no document fields;
    - deleting a saved traveller leaves order travellers untouched.
  - Architecture: `MarketingConsents` is append-only.
  - The new endpoints are added to `EndpointAuthorizationTests`.
  - Vitest: account-page states; the marketing box starts unchecked and the save sends the shown version; the traveller dialog reuses its id on retry.
- **Acceptance criteria:**
  - The customer edits and erases their own profile. The route has no id, only `me`.
  - Marketing is off until explicitly opted in. Each change is recorded with its time and wording version.
  - Up to 9 saved travellers, each saved with a consent. No documents.
  - No value appears in logs, problems or audit.
- **Docs:**
  - `docs/architecture/security.md` (classification rows);
  - `docs/runbooks/personal-data-retention.md` (saved travellers are independent of order copies);
  - the failure catalog, the backlog rows, the checklist (CQ-1, CQ-2, CQ-3).

### C2. Sign-in page and session (about 2.5 days)

- **Goal.** A customer signs in, creates an account, recovers from cancel, failure or expiry, and signs out at the tenant.
- **Backlog:** CUS-11.
- **Backend (`CustomerSessions.cs`, `CustomerSessionEndpoints.cs`):**
  - `GET /session/sign-in` takes `mode=sign-in|sign-up`. Sign-up sets `prompt=create` in `OnRedirectToIdentityProvider`. Other values are 400.
  - `OnMessageReceived`: `access_denied` redirects to `/sign-in?error=cancelled&returnUrl=…`. It is not a security event.
  - `OnRemoteFailure`: redirects to `/sign-in?error=failed&returnUrl=…` and logs the security event. This fixes today's `/?sign-in=failed`, which nothing reads.
  - New anonymous `GET /session/sign-in-options`, rate-limited like sign-in: 200 `{ available }`. `GET /session/sign-in` keeps its 503 contract.
  - New anonymous `GET /session/end-session`:
    - It clears the cookie.
    - It returns OIDC sign-out to the tenant's `end_session_endpoint` when one is configured, otherwise a 302 to `/?signed-out=1`.
    - `SignedOutCallbackPath = /api/v1/session/signed-out`.
  - `POST /session/sign-out` is unchanged.
  - The `returnUrl` is validated as a local path on every path.
- **Frontend:**
  - `sign-in/sign-in-page.ts`, route `sign-in`: `RenderMode.Client`, noindex.
    - It reads a validated `returnUrl`: local only, never `/sign-in*`, default `/`.
    - It shows the `error` messages: cancelled, failed and unavailable.
    - It calls `sign-in-options`. Unavailable disables the buttons.
    - Offers "Sign in" and "Create account".
    - If already signed in, it navigates to `returnUrl`.
  - `customer-session.ts`:
    - `signIn(returnUrl, mode)`;
    - the state becomes `signed-out` with `reason: 'expired'` when a signed-in call gets 401, so the page shows "Your session ended. Sign in again." and keeps the page;
    - `signOut()` does the POST, then goes to `end-session` when `available` is true.
  - All five existing sign-in callers route to `/sign-in?returnUrl=…`, including the C1 account page.
  - `app.html`: "Sign in" link when signed out. When signed in, an accessible "Account" disclosure menu: My trips, Account, Sign out. A site notice shows on `?signed-out=1` and on expiry.
  - The existing session specs are updated, not weakened.
- **Migrations:** none.
- **ADRs:** 0052.
- **Failure scenarios:** F-130 to F-134.
- **Tests:**
  - API, in `CustomerSessionTests`:
    - options unavailable without a tenant; unknown mode is 400;
    - sign-up sends `prompt=create` (a unit test of the redirect event if there is no metadata stub);
    - `access_denied` returns to the cancelled page; remote failure returns to the failed page and logs the security event;
    - a foreign `returnUrl` (`//evil`, `/\evil`, encoded) never reaches a redirect;
    - end-session clears the cookie without a tenant, and redirects to the tenant when one is configured.
  - Vitest: every sign-in-page state, the loop guard, the expiry notice, the menu (keyboard).
  - E2E: unavailable on the production build; the expired session keeps the page (Development stand-in); the menu signs out; axe on `/sign-in`.
- **Acceptance criteria:**
  - Each failure shows a clear message on `/sign-in`.
  - The customer returns only to a local path.
  - Sign-out ends the local session even if the tenant step fails.
- **Docs:**
  - new `docs/runbooks/customer-sign-in.md`:
    - the app registration and its callback and signed-out URIs;
    - the user flow;
    - the Key Vault names `Authentication--CustomerSession--*` and `Authentication--Customers--*`;
    - the shared Data Protection key ring (Q2);
    - a Staging smoke test;
  - `docs/runbooks/README.md`; `docs/architecture/security.md`.

### C3. Booking UX: traveller form, saved-traveller picker, next steps, airline names (about 5 days)

- **Goal.** A Tunisian customer completes the booking unaided, can reuse saved travellers, knows what happens next, and sees airline names after booking.
- **Backlog:** CUS-09, CUS-22 (picker), CUS-15, CUS-04 follow-on, CUS-21 (prefill).
- **Backend (airline names):**
  - `FlightItinerarySegment` (Flights.Contracts) gains an optional trailing `string? MarketingCarrierName`.
  - `FlightItineraries` fills it from the internal `IAirlineDirectory`. Only the name crosses the boundary.
  - `FlightLegSegmentResponse` gains `marketingCarrierName`.
  - Notifications: `FlightSegmentNotice.CarrierName`. The line reads "Tunisair TU 712 …", or the code alone when the name is unknown. Template `Version` goes 2 → 3, and a stored v2 notice still renders.
  - No event or outbox change.
- **Frontend (`booking-page.ts/.html/.css`):**
  - Contact phone uses `shared/phone-field.ts`: +216 preselected, a national number of 4 to 14 digits, sent as E.164 through the existing regex.
  - Nationality and issuing country use the `shared/countries.ts` select. Nothing is preselected.
  - A Latin-letters hint under the names, linked with `aria-describedby`.
  - Below 400 px the code select wraps above the number. Logical CSS properties.
  - Profile prefill: read the profile once and fill the contact fields only if they are empty.
  - Saved-traveller picker per traveller fieldset, only in the travellers step of a payable order:
    - it lists only travellers whose date of birth fits the row's type (`ageForType`);
    - picking fills names, date of birth and gender, never documents;
    - a traveller picked in one row is disabled in the others;
    - a failed, empty or 401 fetch hides the picker;
    - profiles are held in memory only.
  - `booking/next-steps.ts`, `nextSteps(status, product)`: a "What happens next" card for Confirmed, PartiallyConfirmed, Pending, Failed or Abandoned, and Cancelled. Copy only, driven by server statuses.
  - Airline names on the booking page and the itinerary page ("Tunisair TU 712", or the code). Long names wrap.
- **Migrations:** none.
- **ADRs:** none (additive within ADRs 0002, 0024 and 0029).
- **Failure scenarios:** F-135 to F-137.
- **Tests:**
  - Unit (backend):
    - `FlightSelectionsTests`: the name comes from the directory; an unknown airline keeps its code;
    - `NoticeTemplatesTests`: the name comes before the flight number; v2 still renders.
  - API: order flight segments include the airline name; the OpenAPI snapshot.
  - Vitest:
    - +216 default; phone split and join; an invalid number blocks saving; the country list; the hint is linked;
    - the picker filters by type, fills no documents, disables a used traveller, and hides after a failed fetch;
    - the prefill never overwrites what the customer typed;
    - `next-steps.spec.ts`, one case per status and product;
    - the airline name with the code fallback (`ZZ`).
  - E2E: `booking.spec.ts` keeps +216 and fills the number only; flight and hotel journeys assert "What happens next".
- **Acceptance criteria:**
  - The server contract for travellers is unchanged, and server validation stays the authority.
  - The picker never submits by itself.
  - An unknown airline is never blank.
- **Docs:** `docs/architecture/design-system.md` (the phone group pattern), the backlog rows, the checklist (CQ-4).

### C4. My trips and responsive (about 2 days)

- **Goal.** My trips matches the design, and every customer page fits 360, 768 and 1440 px with no horizontal scroll.
- **Backlog:** CUS-17, CUS-28.
- **Backend:** none.
- **Frontend:**
  - `trips-page.ts`:
    - a decorative plane or bed icon (`aria-hidden`) with visually hidden "Flight" or "Hotel" text;
    - a muted badge for Failed, Abandoned and Cancelled, and an info badge for Pending;
    - when a tab is empty and older pages exist, the text "No upcoming trips in your latest bookings", with "Show older trips" right below.
  - Overflow fixes in each page's own CSS only. `overflow-wrap: anywhere` on references, tickets and emails.
- **Tests:**
  - Vitest: product icon and accessible name; muted badge; the "latest bookings" text.
  - E2E:
    - `tests/e2e/support/page-checks.ts` gains `expectNoHorizontalScroll(page)`;
    - new `customer-web/responsive.spec.ts`, no database: `/`, `/hotels`, `/trips` signed out, `/help`, one legal page, `/account` and `/sign-in` signed out, and a 404. Each at 360, 768 and 1440, with axe;
    - database-backed: in the flight and hotel booking journeys, every stage (travellers, payment, confirmed, itinerary) and signed-in `/trips` at the three widths.
- **Migrations, ADRs, failure scenarios:** none.
- **Acceptance criteria:** no horizontal scroll and axe-clean on every listed page at every width.
- **Docs:** backlog rows CUS-17 and CUS-28.

### C5. E-ticket PDF, attachment, resend and download (about 5 days)

- **Goal.** A confirmed booking has a PDF e-ticket itinerary or hotel voucher. It is attached to the confirmation email, downloadable from the booking and itinerary pages, and resendable by the customer.
- **Backlog:** CUS-16 (with NTF-03, CUS-15).
- **Backend (Orders):**
  - Contracts: `ITripDocuments.RenderAsync(orderId)` returns `TripDocument(FileName, Content)` or null. `PrintMembers` hides the content.
  - Customers.Contracts: `IOrderTravellers.GetNamesAsync(orderId)` returns names and types only. It returns null when the order is anonymised.
  - `TripDocumentModelBuilder`:
    - Confirmed items only;
    - flight pages: booking reference, ticket numbers, segments in local time with their zone and the airline name, fare, fee and total;
    - voucher pages: property, address, dates, room, board, guests and cancellation terms in the property's zone, with no price.
  - Application port `ITripDocumentRenderer`. Infrastructure: `MigraDocTripDocumentRenderer` and `FigtreeFontResolver`, set once per process.
    - One page per item.
    - The footer says "The airline's e-ticket record is the authoritative record" and shows the issuer block.
    - `CreationDate` comes from `TimeProvider`.
  - `TripDocumentsOptions` (`Orders:TripDocuments:Issuer`): non-secret, `ValidateOnStart` outside Development.
  - Endpoints in the customer orders group:

    | Endpoint | Answers |
    |---|---|
    | `GET /api/v1/orders/{orderId}/trip-document` | 200 `application/pdf`: attachment, `no-store, private`, `nosniff`. 401; 404 `order-not-found` (no IDOR); 409 `no-documents` or `documents-unavailable`; 429. New limiter `RateLimitPolicies.DocumentDownloads`, 20 per 10 minutes per customer |
    | `POST /api/v1/orders/{orderId}/trip-document-resends` (`Idempotency-Key`) | 202 `{ requestId, requestedAt }`, and a replay returns the same body. 400 `idempotency-key-required`; 404; 409 `no-documents` or `idempotency-conflict`; 429 `resend-limit-reached` (3 per 24 hours) |

  - `TripDocumentResendHandler`, in one transaction: check the owner, require a confirmed item, count the order's requests in the last 24 hours, then insert the request row and the outbox event `orders.TripDocumentsResendRequested`. It adds no timeline entry, because a resend is not a state change.
- **Backend (Notifications):**
  - `EmailMessage.Attachments` and `EmailAttachment`, with content hidden. `RecordingEmailSender` records the attachments.
  - `TripDocumentsResendRequestedHandler` records the new `TripDocumentsResent` kind, one notice per event.
  - `SendNotificationsJob`, for confirmed, partially confirmed and resent notices:
    - it attaches `RenderAsync`;
    - on null, an exception or a size over 5 MB, it sends without the attachment, adds the "download from your booking page" line and logs the `TripDocumentUnavailable` alert;
    - the template version goes 3 → 4.
  - The private notice builders move to an internal `BookingNoticeFacts` class (second use).
- **Frontend:**
  - `booking/trip-document.ts`: `download` (Blob, object URL, browser only) and `resend`.
  - A "Documents" card on the booking page when at least one item is confirmed:
    - "Download PDF";
    - "Email my documents again", with one key per intent reused on retry;
    - states for downloading, sending, sent, limit, not ready and error, in a `role="status"` live region.
  - "Download PDF" next to Print on the itinerary page.
- **Migrations:** Orders `AddTripDocumentResendRequests`: unique index `(CustomerId, IdempotencyKey)` and an index on `(OrderId, RequestedAt)`.
- **ADRs:** 0053. ADR 0024 is not superseded: the attachment is rendered at send time and never stored.
- **Failure scenarios:** F-138 to F-143.
- **Tests:**
  - Unit (Orders):
    - only confirmed items get pages; no birth date, document or contact; no voucher price;
    - local times keep their zone; the hotel deadline is in the property's zone;
    - the renderer emits a valid PDF with one page per item (read back with PdfReader), and Latin Extended names render;
    - invalid resend keys are rejected.
  - Unit (Notifications): a render failure or an oversized document sends without the attachment and alerts; a confirmed notice carries the PDF; a not-booked notice has none; the handler records one notice per event.
  - Integration:
    - a replayed key gives one request and one event; parallel requests with the same key give one effect;
    - the event delivered twice sends one email;
    - the Worker sends the confirmation when names are unavailable.
  - API:
    - another customer's order is 404 and an unauthenticated call is 401;
    - an unconfirmed order is 409; the fourth resend is 429;
    - the PDF headers; a missing key is 400; the same key on another order is 409;
    - the OpenAPI snapshot.
  - Architecture: PDFsharp and MigraDoc stay inside `Modules.Orders`.
  - Vitest: the key is reused on retry; the 429 message; the card is hidden without a confirmed item; the download error is announced; no download runs on the server platform.
  - E2E: the flight and hotel journeys download `application/pdf` and show the resend "sent" status, with axe.
- **Acceptance criteria:**
  - A confirmed booking's email carries the PDF, or a download link if rendering fails. The notice is never lost.
  - A resend sends once per key, at most 3 times a day.
  - The PDF is never stored or logged.
- **Docs:**
  - `docs/architecture/booking-lifecycle.md` and `docs/architecture/security.md`;
  - `docs/runbooks/customer-notices-and-hold-deadlines.md` (the alert and the cap);
  - `docs/product/back-office-plan.md` §3.5: BO-6 reuses the event with `RequestedBy = Staff`;
  - competitive-gap rows CMP-F-23 and CMP-H-14; the checklist (CQ-5, CQ-6); `CLAUDE.md` (the Worker job line).

### C6. Homepage discovery and SEO (about 3 days)

- **Goal.** Indexable route landing pages with a prefilled search, plus a sitemap, robots.txt and canonical and Open Graph tags. Real facts only.
- **Backlog:** CUS-25.
- **Backend:** none.
- **Frontend (customer-web):**
  - `home/landing-routes.ts`:
    - derived from `popularDestinations`, with no second list;
    - slugs are `{city}-to-{city}`, ASCII and lowercase;
    - a `knownLandingRoute` CanMatchFn and `otherRoutesFrom`.
  - Route `flights/:route`, before `**`, loads `FlightSearchPage`. It is prerendered with `getPrerenderParams`.
  - The landing intro:
    - H1 "Flights from Tunis (TUN) to Paris (CDG)";
    - a factual paragraph;
    - the form is prefilled through `prefillRoute()`, with focus on the date;
    - links to the other routes from the same origin;
    - no prices or claims.
  - `seo/seo-tags.ts`:
    - title, description and `og:*` tags;
    - an absolute canonical, only when `PUBLIC_ORIGIN` is configured;
    - the origin token comes from `process.env` on the server and from TransferState in the browser;
    - used on `''`, `hotels`, `help` and the landing pages;
    - legal drafts keep noindex, and booking and trips pages are never canonicalised.
  - `src/server.ts`: `/robots.txt` and `/sitemap.xml`, both read at runtime from `seo/site-pages.ts`:
    - without an origin, robots is `Disallow: /` and the sitemap is 404;
    - with an origin, robots disallows `/booking/` and `/trips` and adds a `Sitemap:` line; the sitemap lists `''`, `hotels`, `help` and every landing slug, XML-escaped.
  - An unknown slug returns the real 404 page with status 404.
- **Migrations, ADRs:** none.
- **Failure scenarios:** F-144, F-145.
- **Tests:**
  - Vitest:
    - unique ASCII slugs; an unknown slug does not match; the landing route has a server entry;
    - prefill and focus; no price text on the page;
    - no canonical without an origin; the canonical is replaced on navigation;
    - robots, sitemap and the 404 without an origin.
  - E2E: an unknown slug is 404; `tunis-to-paris` is prerendered with its H1 (HTML fetched without JS); axe on one landing page.
- **Acceptance criteria:** about 20 prerendered landing pages; no soft 404; staging is never indexed.
- **Docs:** new `docs/runbooks/customer-web-seo.md` (set `PUBLIC_ORIGIN` at build and at runtime), the checklist (CQ-7).

### C7. Promo codes (about 8 days)

- **Goal.**
  - Staff create codes with maker-checker, and customers apply one at checkout.
  - The server computes the discount, stores it in the item's price snapshot and keeps it through revalidation.
  - A use is counted once per order, and released when the order fails or is abandoned.
  - Refunds account for the discount.
- **Backlog:** CUS-26.
- **Backend (Pricing):**
  - `PromoCode`:
    - code of 4–20 characters `[A-Z0-9-]`, product Flight, Hotel or Any, ISO currency;
    - Percent (0.01–99.99) with an optional cap, or Fixed;
    - optional minimum spend; a validity window; a total limit and a per-customer limit (default 1);
    - `UsesHeld`, `RowVersion`.
    - Terms are fixed after the proposal.
    - Transitions:
      - Proposed → Active (another staff member, within 7 days);
      - Proposed → Rejected;
      - Proposed → Withdrawn (proposer only);
      - Proposed → Lapsed (lazily, as for `PricingChange`);
      - Active → Retired (audited).
      - Everything else is illegal.
  - `PromoRedemption`:
    - Reserved → Redeemed or Released;
    - Released → Redeemed only for a late settlement that names it (ADR 0040), logged.
  - `PromoCalculator` (pure):
    - one rounding, half away from zero, with `Money.RoundToMinorUnits`;
    - refused when the discount reaches the customer total;
    - amounts payable at the property are excluded.
  - `PromoCodeHandler` (propose, decide, withdraw, retire) mirrors `PricingChangeHandler`: an Idempotency-Key unique per requester, and audit in `pricing.AuditEntries` in the same save.
  - `IPromoCodes.ReserveAsync` (Contracts): idempotent by `OrderId`; re-quotes or swaps the code in one save. The rejections are Invalid (one value for not found, inactive, expired or full, so codes cannot be enumerated), ProductNotCovered, CurrencyNotCovered, MinimumSpendNotMet, CoversWholePrice and AlreadyUsed. A failure to read returns 503 (fail closed).
  - Worker handlers:
    - settled Confirmed or PartiallyConfirmed redeems the redemption;
    - NotBooked, `OrderAbandoned` and `OrderPromoCodeRemoved` release it;
    - each checks the current state, so duplicates and out-of-order events are no-ops.
- **Backend (Orders):**
  - `ItemPrice` gains `Discount`, with `Total = Supplier + Markup + ServiceFee − Discount > 0`. `SameAmountsAs` ignores the discount.
  - `CustomerRefund` subtracts the discount share: floor 0, capped at the amount paid.
  - `Order.ApplyDiscount` and `RemoveDiscount`:
    - allowed only while AwaitingPayment with no authorisation;
    - each appends a timeline entry.
  - `ApplyPromoCodeHandler` uses `FindOwnedAsync` (no IDOR). `RemovePromoCodeHandler` publishes `OrderPromoCodeRemoved` on the outbox.
  - `AuthorizeCheckoutHandler.Revalidate`: when a repriced item carries a discount, it calls `ReserveAsync` again.
    - If the discount changes, the new discount is saved with a timeline entry.
    - Checkout returns 422 `promo-discount-changed` and nothing is authorised.
  - `OrderBookingSettled` gains a trailing `PromoRedemptionId`.
  - Payments is unchanged.
- **Endpoints:**

  | Endpoint | Policy | Answers |
  |---|---|---|
  | `PUT /api/v1/orders/{orderId}/promo-code` (`code`) | customer, write limit | 200 OrderResponse; 400; 401; 404; 409 `order-not-awaiting-payment` or `payment-started`; 422 `promo-code-rejected` with `reason`; 429; 503 |
  | `DELETE /api/v1/orders/{orderId}/promo-code` | customer | 200 (also when no code is applied); 404; 409 |
  | `GET /api/admin/v1/pricing/promo-codes`, `GET /{id}` | `pricing.read` | List (status, cursor, limit up to 100) and detail with use counts |
  | `POST /api/admin/v1/pricing/promo-codes` (`Idempotency-Key`) | `pricing.propose` | A replay is 200; a conflicting payload is 409; a live duplicate is 409 `promo-code-exists` |
  | `POST /{id}/decisions` | `pricing.approve` | Self-approval is 403 with a security event; a stale decision is 409 |
  | `POST /{id}/withdrawal`, `POST /{id}/retirement` | `pricing.propose` | Audited |

  - `OrderResponse` adds `discount` and `promoCode`. Both contracts and both clients are regenerated.
- **Frontend:**
  - customer-web booking page:
    - a "Have a promo code?" disclosure;
    - states: applying, applied with Remove, rejected per reason ("This code isn't valid" for Invalid), try again, and locked once payment has started;
    - `price-breakdown.ts` shows the server's discount line;
    - the 422 at checkout shows the new total.
    - No discount maths in the UI.
  - admin-web `pricing/promo-codes.ts`:
    - list with a status filter, a propose form and a detail view;
    - approval actions are hidden from the proposer;
    - one key per proposal;
    - states: loading, empty, error and forbidden.
- **Migrations:**
  - Pricing `AddPromoCodes`:
    - status CHECKs;
    - unique `Code` where Status is Proposed or Active;
    - unique `(ProposedBy, IdempotencyKey)`;
    - unique `PromoRedemptions(OrderId)` where Status is not Released;
    - an index on `(PromoCodeId, CustomerId, Status)`.
  - Orders `AddItemPromoDiscount`:
    - `FlightOrderItems` (which holds every item) gains the discount and promo columns;
    - the `CK_FlightOrderItems_PriceBreakdown` CHECK includes the discount;
    - deploy both hosts together.
- **ADRs:** 0054.
- **Failure scenarios:** F-146 to F-154.
- **Tests:**
  - Unit:
    - every PromoCode and PromoRedemption transition;
    - the calculator (TND 3 dp rounding, cap, whole price, currency);
    - `ItemPrice` (refund share, Total above 0, `SameAmountsAs`);
    - `Order` (apply after authorisation is illegal, timeline);
    - `AuthorizeCheckoutHandler` (discount changed, Pricing unavailable).
  - Integration (Testcontainers):
    - parallel apply reserves once;
    - limits hold under parallel orders;
    - release on abandoned or NotBooked, with duplicates as no-ops;
    - redeem on confirm;
    - the CHECK rejects an inconsistent discount.
  - API:
    - the permission matrix for all six staff endpoints;
    - cross-customer apply is 404; self-approval is 403;
    - propose replay and conflict;
    - rejection reasons do not reveal whether a code exists;
    - snapshots.
  - Architecture: only Orders calls `IPromoCodes`.
  - Vitest: the booking-page promo states, the breakdown line, the admin form and the hidden actions.
  - E2E:
    - an admin proposes and the second local staff member (Finance) approves;
    - the customer applies the code and pays with the mock;
    - the captured amount equals the discounted total.
  - Regression: the F-08 and refund suites.
- **Acceptance criteria:**
  - A different amount is never charged silently.
  - Exactly one use per order.
  - A self-approved code never goes live.
- **Docs:**
  - `docs/architecture/booking-lifecycle.md` and `docs/architecture/overview.md`;
  - `docs/runbooks/pricing-rules.md` (promo codes);
  - status-line notes on ADRs 0015 and 0038;
  - the checklist (CQ-8).

**Total: about 30 working days.** The order follows the dependencies:
- C1 provides the profile, the saved travellers and the shared phone field to C3.
- C2 rewires every sign-in caller once the account page exists.
- C3 adds airline names before C5 prints them.
- C4 runs after the new controls, to catch the overflow they add.
- C7 goes last because it touches money.

---

## 6. Failure scenarios (F-125 to F-154)

| ID | Chunk | Scenario | Expected | Level |
|---|---|---|---|---|
| F-125 | C1 | Cross-customer saved-traveller PUT or DELETE | 404, no change, nothing disclosed | A |
| F-126 | C1 | Duplicate or parallel saved-traveller PUT with the same id | One row | I (concurrency) |
| F-127 | C1 | Opt-in against an outdated wording | 409, nothing recorded; withdrawal always accepted | U, A |
| F-128 | C1 | Consent history | Append-only; a same-state request records nothing | I, architecture |
| F-129 | C1 | Profile or traveller values in logs, problems or audit | Never present (field names only) | A (log capture) |
| F-130 | C2 | Session expires or is refused mid-page | Notice, page kept, sign-in returns to it | frontend U, E |
| F-131 | C2 | Remote sign-in cancelled (`access_denied`) or failed | `/sign-in?error=cancelled|failed`, no session; a security event for failed only | A, E |
| F-132 | C2 | Tenant not configured | Options say unavailable, the page shows a message, a direct hit gets 503 | A, U, E |
| F-133 | C2 | Open redirect through `returnUrl` on sign-in, cancel or failure | Local paths only, otherwise `/` | A, U |
| F-134 | C2 | Tenant end-session unreachable | Local session already gone | A |
| F-135 | C3 | Airline outside the directory | Shown by its code on the page, itinerary, email and PDF; never blank | U, frontend U |
| F-136 | C3 | Saved-traveller or profile fetch fails, is empty or 401 | Picker and prefill skipped; the form still completes | frontend U |
| F-137 | C3 | A notice stored with template v2 is sent after the v3 deploy | Renders without airline names | U |
| F-138 | C5 | Rendering fails, the document is over 5 MB, or travellers are unreadable at send time | Email sent without the attachment, with the download line; `TripDocumentUnavailable` alert | U, I |
| F-139 | C5 | Double click or replayed resend key | One request, one event, one notice, one email; the same key on another order is 409 | I, concurrency |
| F-140 | C5 | Resend flood | The 4th request in 24 hours is 429 and nothing is written | A |
| F-141 | C5 | Another customer's order, or unauthenticated, on download or resend | 404 or 401; nothing rendered or written | A |
| F-142 | C5 | No confirmed item, a partially confirmed order, or anonymised travellers | 409 `no-documents`; confirmed items only; 409 `documents-unavailable` | U, A |
| F-143 | C5 | The document leaks data | No birth date, gender, document number, contact or voucher price; `no-store` | U, A |
| F-144 | C6 | Unknown landing slug | Real 404 with status 404, never a soft 200 | U, E |
| F-145 | C6 | No public origin configured | Robots disallows all, sitemap 404, no canonical | U |
| F-146 | C7 | Parallel apply on one order, or one order trying two codes | Exactly one non-Released redemption; `UsesHeld` +1 | I, concurrency |
| F-147 | C7 | Parallel orders against a total limit or a per-customer limit of 1 | Exactly one reservation | I |
| F-148 | C7 | Order abandoned or settled NotBooked; duplicate or out-of-order events | Released once; `UsesHeld` −1; duplicates are no-ops | U, I |
| F-149 | C7 | Repricing at checkout changes or voids the discount | 422 `promo-discount-changed`, no authorisation, never a silent new amount | U, A |
| F-150 | C7 | Pricing unreadable during apply; Pricing commits but the Orders save fails | 503 and no discount; a retry returns the same redemption; abandonment releases it | U, A |
| F-151 | C7 | Refund of a discounted item | ADR 0038 formula minus the discount share, floor 0, capped at the amount paid | U |
| F-152 | C7 | Promo maker-checker breach: self-approval, approval after 7 days, parallel decisions, foreign withdrawal | Refused; one decision wins (the other 409); security event on self-approval | U, A |
| F-153 | C7 | Code applied after authorisation or outside AwaitingPayment | 409, no change | U |
| F-154 | C7 | Cross-customer promo PUT or DELETE | 404 | A |

---

## 7. Rules for every chunk

- Build, test and review each chunk before the next. Targeted tests during development. The full backend suite runs once before the PR (WSL).
- Update `docs/progress.md`, the failure catalog, the backlog rows (`docs/product/ota-requirements-gap-backlog.md`), the runbooks, `docs/requirements/open-questions.md` and `docs/requirements/business-questions-checklist.md` in the same change.
- Run a reviewer agent for C1, C2, C5 and C7 (PII, security, money, boundaries), and `production-review` before the PR.
- Every new endpoint goes into `EndpointAuthorizationTests`, both allowed and forbidden.
- One `dotnet format` check and one design pass at the end.
- Final gate:
  - both apps' production builds;
  - `check:admin-web-csp`, `check:app-boundaries` and `check:api-client`;
  - the full Playwright suite with `E2E_FLIGHTS_DB` and every migration above applied to the local database;
  - then the PR.
