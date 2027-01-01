# OTA requirements and gap backlog

**Version 1 (2026-10-11).** This is the traceable inventory behind the [production readiness assessment](ota-production-readiness-assessment.md). The narrative, the rationale and the sources are in that document; this file is the working list.

## How to read this backlog

**Status vocabulary:**
- **Verified:** implemented and verified.
- **Insufficiently verified:** implemented but insufficiently verified.
- **Partial:** partially implemented.
- **Mocked:** mocked or simulated.
- **Not implemented**
- **External:** blocked by an external dependency.
- **Business decision:** requires a business decision.
- **Legal:** requires legal or regulatory confirmation.
- **N/A:** not applicable to the agreed scope.

"Verified" means a named test exists and the suite ran green in CI (2026-10-10). Against mocks, it never means proven with real suppliers.

**Priority:**
- **P0:** pilot blocker.
- **P1:** needed before full production.
- **P2:** benchmark parity, after launch.
- **P3:** nice to have.

**Effort:** conventional developer-days, low / likely / high, for one developer, excluding external waiting. The calendar effect is in the [roadmap](ota-delivery-roadmap.md).

**Milestones:**
- **Demo**
- **M1:** foundations, no external dependency.
- **M2:** hosting and Staging.
- **M3:** integrations and Gate 3 sandbox.
- **M4:** product completion and UAT.
- **Pilot:** Gate 5.
- **Prod:** Gate 6.
- **Post:** after launch.

**Evidence paths:** relative to the repository root. `Api`, `Orders` and so on abbreviate `src/backend/Hosts/Api`, `src/backend/Modules/Orders/Modules.Orders`, and similar. `cw` = `src/frontend/projects/customer-web/src/app`; `aw` = `src/frontend/projects/admin-web/src/app`.

Each table below has two parts, matched by ID:
1. **What we have:** what production needs, what exists today, and the evidence.
2. **What to do:** the work, its priority, effort, done criterion and milestone.

---

## BIZ: business operations

### What we have

| ID | Capability | Who | Production behaviour | Current, with evidence | Status |
|---|---|---|---|---|---|
| BIZ-01 | Legal operating basis | Business | Licensed travel agency (cat. A/B); ministry notified before the site launches; ONTT guarantee | Nothing in the repository | Legal |
| BIZ-02 | Pilot product scope | Business | Flights only for the pilot; hotels in phase 2 | Both built on mocks (progress rows 5, 21–25) | Business decision |
| BIZ-03 | Revenue model: markup and service fee | Finance | Server-side configurable markup and fee per product, route or cabin; shown in the price breakdown; snapshot on the order | Pricing module (ADR 0038): one rule per product, currency, route and cabin; customer total = net supplier price + markup + service fee, priced at search, selection and revalidation (fail closed), snapshotted on the order item (DB CHECK); suppliers get the net price; refunds include the markup share and the fee (`Refunds:RefundServiceFee`); F-05 to F-09 Done. Rates themselves: Q18 | Implemented (rates open, Q18) |
| BIZ-04 | Cancellation, refund and change policy | Customer, Ops | Policy per fare rules plus an agency fee; legally required withdrawal handling | ADR 0027 (configurable fee, none by default); hotel terms snapshotted | Legal |
| BIZ-05 | Financial reconciliation, basic | Finance | Daily export matching captures and refunds to gateway settlement | Booking and payment state reconciliation only (`Payments/Application/PaymentAttemptReconciliation.cs`) | Not implemented |
| BIZ-06 | Financial reconciliation, full | Finance | Gateway payouts, supplier and BSP statements against bookings; variance queue | none | Not implemented |
| BIZ-07 | Disputes and chargebacks | Finance | Record disputes, evidence pack, outcomes | none | Not implemented |
| BIZ-08 | Invoicing and e-invoicing | Finance, Customer | Invoices or receipts for fees; TTN El Fatoora where it applies; stamp duty | none | Legal |
| BIZ-09 | Support channels | Customer, Ops | Support mailbox and phone, ticket references, links from errors | Q12: email; reply-to setting in Notifications; no customer entry points | Partial |
| BIZ-10 | Operational ownership | Business | Named owners: on-call, finance, privacy, supplier desk | none | Business decision |
| BIZ-11 | KPIs and reporting | Business | Sales, margin, conversion, refunds, supplier errors | One metric: `travelbooking.orders.booking_outcomes` | Not implemented |

### What to do

| ID | Missing / recommended work | Depends on | Pri | Effort | Done when | Milestone |
|---|---|---|---|---|---|---|
| BIZ-01 | Client obtains or confirms the licence; engineering adds licence details to legal pages | counsel | P0 | — | Licence number shown; notification evidenced | Pilot |
| BIZ-02 | Confirm flights-only pilot | client | P0 | — | Decision recorded in open-questions | M1 |
| BIZ-03 | Fee/markup engine with maker-checker configuration and audit | client rates | P0 | 5/8/12 | Price = supplier + fee, computed server-side, snapshotted; config change needs a second approver | M1 |
| BIZ-04 | Counsel opinion on the withdrawal right (R-12); encode the fee and quote | counsel | P0 | 2/3/5 | Terms approved; quote shown before confirm | M4 |
| BIZ-05 | Settlement import or export; variance report | gateway | P0 | 3/5/8 | Daily report; zero unexplained variance in the pilot | M4 |
| BIZ-06 | Statement import and matching | supplier | P1 | 5/10/15 | Monthly close reconciles | Prod |
| BIZ-07 | Dispute record and admin screen | gateway | P1 | 3/5/8 | A dispute can be logged and tracked to outcome | Prod |
| BIZ-08 | Tax adviser decision; invoice generation (+ TTN integration if required) | tax adviser | P0 (if required) | 5/10/20 | Compliant invoice for every fee-bearing order | M4 |
| BIZ-09 | Support page, contact links, order reference on every message | — | P0 | 2/3/5 | Every error has a support path | M4 |
| BIZ-10 | Client names owners; runbooks name the roles | client | P0 | — | RACI signed | Pilot |
| BIZ-11 | KPI definitions; dashboard (see ADM-08) | client | P1 | in ADM-08 | KPIs visible daily | Prod |

---

## CUS: customer portal

### What we have

| ID | Capability | Production behaviour | Current, with evidence | Status |
|---|---|---|---|---|
| CUS-01 | Flight search, one-way and return | Validated search, cabin, 1–9 passengers | `cw/flights/flight-search-page.ts`; E2E `tests/e2e/specs/customer-web/flight-search.spec.ts` | Verified (mock) |
| CUS-02 | Multi-city | Up to 6 legs | Disabled "Soon" (`flight-search-page.html:36`) | Not implemented |
| CUS-03 | Airport and city autocomplete | Type a city or airport name, in FR/AR | Batch 6 (F-90): `GET /api/v1/flights/airports` (anonymous, Anonymous rate limit, `Cache-Control: public, max-age=3600`) over our own airports dataset (121 airports, every Tunisian commercial airport; city, airport-name and code search, diacritics folded); customer-web From and To are an ARIA 1.2 combobox (`cw/flights/search/airport-combobox.ts`): typing "Tunis" and choosing sets TUN, a typed three-letter code still searches when the lookup is down or rate-limited. English names only. Deferred: FR/AR names and aliases (L10N), a city as "any airport" (metro codes, depends on the supplier, Q6), search by country name, a licensed dataset (replace behind `IAirportDirectory`), hotel destination autocomplete | Done (English) |
| CUS-04 | Results: sort and filters | Price, duration, stops, time, airline name, refundable, baggage | Sort ×3; filters for stops, time, airline (by name from our 50-airline dataset, the code when unknown), maximum price (one currency only), maximum journey time (only when every leg's time is known; `durationMinutes` per slice), checked bag and refundable (only when the fare states them) (`cw/flights/flight-filtering.ts`, batch 6). C3: airline names on the booking page, the itinerary page and the confirmation email (`FlightItinerarySegment.MarketingCarrierName`, `marketingCarrierName`, notice template v3; the code when unknown, F-135). Deferred: airline logos | Done |
| CUS-05 | Fare details: baggage, rules | Bags, cabin bag, refund and change rules, fare family | Short summary (`flight-format.ts`); full rules absent | Partial |
| CUS-06 | Price breakdown | Base, taxes, fees per passenger type, agency fee | customer-web renders the server breakdown (per passenger type fare and taxes, service fee, total) at selection and at payment, and the price-changed panels show the fee change; results say "incl. service fee"; orders return `priceBreakdown` (fare, fee, total), never the markup or net price (ADR 0038) | Implemented |
| CUS-07 | Price change, expiry, sold out | Explicit acceptance; never charge more silently | F-01/02/03; unit and E2E tests | Verified |
| CUS-08 | Hotel search and results | Destination name, multi-room, photos, filters | One room, IATA city code, no media (`cw/hotels`) | Partial (mock) |
| CUS-09 | Traveller entry | Validated names (Latin), date of birth for passenger type, contact | `cw/booking/booking-page.ts` (C3: the +216 phone field, country selects for nationality and issuing country, a Latin-letters hint linked to the names); Customers endpoints; `OrderTravellerEndpointTests` | Verified |
| CUS-10 | Travel documents | Only when required; encrypted | ADR 0020; mock ZDR | Verified |
| CUS-11 | Sign-in, sign-out, session expiry | Real identity provider; federated sign-out | BFF (ADR 0028); C2 (ADR 0052): `cw/sign-in/sign-in-page.ts` (`/sign-in`: sign in or create account with `prompt=create`, cancelled, failed and unavailable messages, local return paths only), `GET /session/sign-in-options`, federated sign-out `GET /session/end-session`, the expiry notice that keeps the page, the header Account menu; `CustomerSessionTests` (21 tests, 36 cases), F-130 to F-134. Development identity only until the tenant exists | Insufficiently verified (code done; no tenant yet) |
| CUS-12 | Order creation, idempotent | One order per selection and key | `Orders/Application/CreateOrderHandler`; unique indexes | Verified |
| CUS-13 | Tunisian card payment | Hosted gateway page, 3DS, TND | Mock test methods; Stripe test keys only | External |
| CUS-14 | Payment states | Pending, declined/retry, 3DS, booking pending, failed | `booking-page.ts`; E2E decline then retry | Verified (mock) |
| CUS-15 | Confirmation | Reference, itinerary, what happens next | Booking page; the confirmation email lists the flights (local times with zones) and ticket numbers (batch 4); a printable itinerary page; C3: a "What happens next" card per status and product (`cw/booking/next-steps.ts`). C5: the PDF. No FR/AR | Done (EN) |
| CUS-16 | E-ticket, itinerary, voucher | Ticket numbers, PDF, email, resend | Batch 4: ticket numbers on the order API and booking page; the e-ticket confirmation email (flights and ticket numbers; the stay for hotels); a printable HTML itinerary for flights and hotels (`/booking/:orderId/itinerary`). C5 (ADR 0053): the PDF itinerary and voucher, attached to the confirmation, downloaded and emailed again by the customer. Left: FR/AR, a staff resend (BO-6), tickets per passenger, the issuer's details (Q30) | Done for customers (EN) |
| CUS-17 | My trips | Upcoming/past, route, dates, status | `cw/trips/trips-page.ts`: route codes or the hotel, dates, upcoming/past, reference, price; C4: a plane or bed icon with visually hidden "Flight" or "Hotel", status tones (success for Confirmed/PartiallyConfirmed, info for Pending, muted for Failed, Abandoned and Cancelled), and an empty tab with older pages left says "No upcoming trips in your latest bookings" above "Show older trips". Deferred: a server-side upcoming filter, airline logos | Done |
| CUS-18 | Cancellation with quote | Show refundable amount before confirming | Request only (ADR 0029). Staff see the refund quote before cancelling (ADR 0037, F-41); batch 4: the customer sees an indicative quote before asking (`GET /api/v1/orders/{orderId}/cancellation-quote`, F-68); staff still cancel. Self-service cancellation waits on Q22 | Partial |
| CUS-19 | Refund tracking | Refund amount and status on the booking | Batch 4: `refunds` on `GET /api/v1/orders/{id}` (customer status, amount once approved, dates; F-68) and on the booking page | Done |
| CUS-20 | Changes and exchanges | Date change and re-issue | none | Not implemented |
| CUS-21 | Account and profile | Profile, contact, preferences | `cw/account/account-page.ts`, `profile-form.ts`; `/api/v1/customers/me/profile` (ADR 0051); `CustomerAccountTests` | Verified (C1; booking contact prefill C3) |
| CUS-22 | Saved travellers | With consent | `cw/account/saved-travellers.ts`; `/api/v1/customers/me/travellers` (ADR 0051); `CustomerAccountTests` | Verified (C1: API and account page; C3: the booking-page picker, F-136) |
| CUS-23 | Legal pages and consent | CGV/terms, privacy, cookies, agency identity, withdrawal right, price validity | Batch 7: four prerendered shells (`/legal/terms`, `/legal/privacy`, `/legal/cookies`, `/legal/notice`), linked from the footer, each with a "Draft awaiting counsel" notice, the topics it will cover and robots noindex; only facts already true (company, head office and email; the cookies the site sets). No legal wording | Shells done; texts await counsel (Q25) |
| CUS-24 | Support, 404 and error pages | Branded 404/500, help | Batch 7 (F-91): a wildcard route to a branded 404 page sent with HTTP 404 and `no-store` (an unknown legal slug too; the URL is never echoed); a static branded 500 page sent by the SSR error handler with HTTP 500 and `no-store`, plain text if it cannot be read; a prerendered help page (`/help`) with the footer contact channels, finding a booking, references, cancellation requests (Q22) and offline-only bookings (Q13); Help in the footer | Done |
| CUS-25 | Homepage discovery | Popular routes, offers, SEO landing pages | Home page routes, offers and places; C6: 18 prerendered route pages with a filled-in search, description, Open Graph and canonical tags, `robots.txt` and `sitemap.xml` (off until `PUBLIC_ORIGIN` is set, Q32) | Done |
| CUS-26 | Promotions and promo codes | Server-side validated discounts | C7 (ADR 0054): promo codes with maker-checker in admin-web, limits, one use per order, applied on the booking page. Left: automatic offers and strike-through prices | Done for promo codes |
| CUS-27 | Accessibility | WCAG 2.2 AA | axe on all E2E journeys (`tests/e2e/support/page-checks.ts`) | Verified (EN, LTR) |
| CUS-28 | Responsive | 360/768/1440, no horizontal scroll | Flights E2E at 360/390/768; C4: `expectNoHorizontalScroll` and `expectFitsEveryWidth` (`tests/e2e/support/page-checks.ts`), `customer-web/responsive.spec.ts` (home, hotels, trips and account signed out, help, a legal page, sign-in, 404, each at 360/768/1440 with axe), and every booking stage, the itinerary and signed-in My trips in the flight and hotel journeys at the three widths; references, ticket numbers and emails wrap (`overflow-wrap: anywhere`) | Done |
| CUS-29 | Notification preferences and marketing opt-in | Explicit opt-in (R-4) | `cw/account/marketing-preference.ts`; `/api/v1/customers/me/marketing-consent`, append-only `customers.MarketingConsents` (ADR 0051) | Verified (C1; no marketing email is sent until a sender exists, BO-19) |

### What to do

| ID | Missing / recommended work | Pri | Effort | Done when | Milestone |
|---|---|---|---|---|---|
| CUS-01 | Run against the real supplier | P0 | in FLT | Same journeys against the sandbox | M3 |
| CUS-02 | Multi-city form and API | P2 | 4/6/10 | Multi-city searchable and bookable | Post |
| CUS-03 | Airport and city lookup API + autocomplete | P0 | 7/12/18 | Selecting "Tunis" sets TUN; keyboard accessible. Done in batch 6 (English); FR/AR names with L10N. Data source: our curated list until the Amadeus Enterprise location API replaces it behind `IAirportDirectory` (decided 2026-12-28) | M4 |
| CUS-04 | Airline names, duration and price filters | P1 | 3/5/8 | Filters match the benchmark list. Done in batch 6 | Prod |
| CUS-05 | Detailed fare rules (supplier-dependent) | P1 | 2/4/6 | Rules visible before payment | Prod |
| CUS-06 | Render the breakdown + fee line | P0 | 2/3/5 | Breakdown on selection and payment matches the server | M1 |
| CUS-07 | — | — | — | Re-verify with the real supplier | M3 |
| CUS-08 | Hotels phase 2 (see HTL) | P1 | 8/12/18 | Benchmark hotel UX | Post |
| CUS-09 | +216 default, country picker, transliteration hint | P0 | 2/3/5 | Tunisian traveller completes the form unaided. C1: the shared `shared/countries.ts` and `shared/phone-field.ts` (+216 preselected, E.164), used on the account page. Done in C3 on the booking form (phone field, country selects, Latin-letters hint) | M4 |
| CUS-10 | Identity card (CIN) rules if suppliers accept it | P1 | 1/2/3 | Per supplier requirement | Prod |
| CUS-11 | Provision the tenant; Staging smoke test (end-session built in C2) | P0 | 3/5/8 (in PLT-05) | Real sign-in in Staging, following `docs/runbooks/customer-sign-in.md` | M2 |
| CUS-12 | — | — | — | — | — |
| CUS-13 | Redirect entry mode, return page, TND 3-decimal fix (`booking/stripe.ts` `minorUnits`) | P0 | in PAY-01 | Sandbox payment completes and returns | M3 |
| CUS-14 | Add redirect-return states | P0 | in PAY-01 | All states with the real gateway sandbox | M3 |
| CUS-15 | Printable itinerary, next steps | P0 | in CUS-16 | Customer can print or save. Next steps done in C3, the PDF in C5 | M4 |
| CUS-16 | Ticket numbers from the supplier; PDF itinerary in FR/AR/EN; email attachment; resend | P0 | 6/10/16 | E-ticket received in Staging | M4 |
| CUS-17 | Route, dates, upcoming/past | P1 | 2/3/5 | Trips list matches the design | M4 |
| CUS-18 | Quote from fare rules or supplier (needs FLT-04) | P0 | in FLT-04 | Quote shown; staff complete it | M4 |
| CUS-19 | Add refund summary to the order API and UI | P0 | 2/3/5 | Customer sees refund state | M4 |
| CUS-20 | Supplier exchange API; at launch, support handles it | P2 | 10/15/25 | — | Post |
| CUS-21 | Basic account page | P1 | 3/5/8 | Profile editable. Done in C1 (customer-site plan) | Prod |
| CUS-22 | Traveller profiles with consent | P2 | 5/8/12 | API and account page done in C1; the booking picker done in C3 | Post |
| CUS-23 | Counsel drafts; pages, footer, terms checkbox with evidence (see CMP-02) | P0 | 3/5/8 | Counsel sign-off; acceptance recorded per order. Shells and footer links done in batch 7; texts await counsel (Q25) | M4 |
| CUS-24 | Wildcard route, SSR 500 page, help page | P0 | 2/3/5 | No unbranded errors. Done in batch 7 | M4 |
| CUS-25 | Popular Tunisian routes, SEO pages | P1 | 3/5/8 | Done in C6; the public domain is open (Q32) | Prod |
| CUS-26 | Promotion engine with maker-checker | P2 | 8/12/18 | Promo codes done in C7; policy open (Q33) | Post |
| CUS-27 | Re-run in FR and AR (RTL) | P0 | in L10N | axe passes in all locales | M4 |
| CUS-28 | E2E responsive checks for booking, trips, hotels | P1 | 1/2/3 | No overflow on any page | M4 |
| CUS-29 | Opt-in capture and preference page | P0 | 2/3/5 | Opt-in recorded with timestamp and text version. Done in C1 (draft wording until counsel, Q27) | M4 |

---

## ADM: admin and operations

### What we have

| ID | Capability | Current, with evidence | Status |
|---|---|---|---|
| ADM-01 | Order queues and search | `aw/orders/order-queue.ts`; `GET /api/admin/v1/orders`, `/orders/search`; E2E `operations.spec.ts` | Verified |
| ADM-02 | Order detail and timeline | `aw/orders/order-detail.ts`; append-only `OrderTimeline` | Verified |
| ADM-03 | Booking review resolution | ADR 0025; `AdminOperationsEndpointTests` | Verified (mock) |
| ADM-04 | Payment and refund review resolution | `aw/payments/payment-detail.ts`; `ResolvePaymentReviewHandler` | Verified (mock) |
| ADM-05 | Refund cases with maker-checker | `Orders/Domain/RefundCase.cs` (SelfApproval); `CheckoutBookingTests.Parallel_approvals_refund_once...` | Verified |
| ADM-06 | Cancellation request queue | `aw/cancellations/cancellation-requests.ts`; backend cancellation-request tests in `Api.IntegrationTests` (no admin unit spec, no E2E) | Insufficiently verified |
| ADM-07 | Legal hold and release with maker-checker | ADR 0026; `aw/legal/*` | Verified |
| ADM-08 | Dashboard and KPIs | BO-1 backend: `GET /api/admin/v1/orders/queue-counts` (queue sizes; a count only with the permission of its list); `AdminOrderEndpointTests.Queue_counts_match_the_queues...`; admin-web start page: one tile per queue the account may list, linking to it (`home/dashboard.ts`, `dashboard.spec.ts`, E2E `operations.spec.ts`); no KPIs or money figures yet (BO-19) | Partial |
| ADM-09 | Order filters and customer search | BO-1 backend: `/orders/search` by reference/id, ticket number, traveller surname (`customers.read`), created date (UTC, ≤ 92 days), item status, product; `AdminOrderEndpointTests` search tests; admin-web `/orders/search` (criteria in the URL, surname field only with `customers.read`; `order-search.spec.ts`, E2E `operations.spec.ts`); no customer email lookup (BO-2), no channel (BO-13) | Partial |
| ADM-10 | Payments list and settlement view | Per-attempt detail only | Partial |
| ADM-11 | Global audit view and export | `AuditEntries` per schema (`BuildingBlocks/Audit/AuditLog.cs`); no screen | Partial |
| ADM-12 | Reports and CSV exports | none | Not implemented |
| ADM-13 | Configuration with maker-checker | admin-web "Pricing rules" (`/pricing`): rules table, propose (create, change, retire) with a ticket reference, pending changes before/after, approve or reject by a different person, withdraw by the proposer; audited (ADR 0038, F-67). Supplier enablement flags: not yet | Partial (pricing done; supplier flags open) |
| ADM-14 | Customer lookup and support notes | Customer id only | Not implemented |
| ADM-15 | Supplier and gateway health | none | Not implemented |
| ADM-16 | Ticketing operations | Ticket numbers, deadline and the ticketing states in the order detail; four alerts with a runbook (ADR 0036). No staff action to record or reissue tickets yet | Partly implemented |
| ADM-17 | Outbox dead-letter replay | Batch 5 (ADR 0040, F-80): `OutboxDeadLetters` (BuildingBlocks), `GET`/`POST /api/admin/v1/outbox/{orders|payments}/dead-letters[/{id}/replay]` (`outbox.read`, `outbox.replay`; no payload returned; one conditional update plus its audit row, so one replay per dead letter); admin-web "Undelivered messages". Deferred: bulk replay; Payments webhook dead letters (`PaymentNotificationHandling`, not the outbox) | Done |
| ADM-18 | Booked-after-release queue | Batch 5 (ADR 0040, F-28): `Order.FoundBookedAfterFailure` (Failed → ManualReview, `BookedAfterReleaseAt`), the "Booked after release" queue, a supplier cancel for late flights (`.../supplier-cancellations`), accept only while the hold is held; admin-web banner and action. (The old reference `BookingOrchestrator.cs:314-318` was stale: the alert is `LogBookingFoundAfterFailure`.) Deferred: re-authorizing payment (Q24; the default is cancel); a supplier cancel for hotels (`IHotelBookings` has none: desk record) | Done (resolved by cancel; re-authorize deferred to Q24) |
| ADM-19 | Unit specs for untested pages | 5 admin pages lack specs | Partial |

### What to do

| ID | Missing / recommended work | Pri | Effort | Done when | Milestone |
|---|---|---|---|---|---|
| ADM-01 | — | — | — | — | — |
| ADM-02 | Show ticket numbers and fulfilment state | P0 | in FLT-03 | Ticketing visible | M3 |
| ADM-03 | Re-verify with the real supplier | P0 | in FLT | Review check calls Amadeus | M3 |
| ADM-04 | — | — | — | — | — |
| ADM-05 | Second approver set up per environment | P0 | — | Two Finance or Administrator people assigned | Pilot |
| ADM-06 | Add spec; link to refund case | P1 | 0.5/1/2 | — | M4 |
| ADM-07 | — | — | — | — | — |
| ADM-08 | Light dashboard: today's bookings, failures, queues, revenue | P1 | 3/5/8 | Ops sees state at a glance | M4 |
| ADM-09 | Date, status, product, customer email (hashed lookup) filters | P0 | 3/5/8 | Support finds an order from a customer call | M4 |
| ADM-10 | Payments list with filters; settlement status | P0 | 2/4/6 | Finance lists captures and refunds by day | M4 |
| ADM-11 | Read-only audit viewer across schemas (via contracts) + export | P1 | 3/4/6 | Auditor can review admin actions | M4 |
| ADM-12 | CSV exports: orders, payments, refunds | P0 | 2/3/5 | Finance exports for the day | M4 |
| ADM-13 | Fee/markup settings UI (with BIZ-03); supplier enablement flags | P0 | 2/4/6 | Change needs a second approver; audited | M4 |
| ADM-14 | Customer view: orders and contact (PII access audited) | P1 | 3/5/8 | Support verifies a caller | M4 |
| ADM-15 | Provider error rates from telemetry | P2 | 2/3/5 | — | Post |
| ADM-16 | Issue/track ticket, view deadline (per ticketing party) | P0 | in FLT-03 | Staff can act on a ticketing failure | M3 |
| ADM-17 | Admin list and replay of failed outbox messages (permissioned, audited) | P0 | 2/3/5 | Replayed capture captures once (test) | M1 |
| ADM-18 | Persist as a review item; resolve by re-authorize or cancel | P0 | 2/3/5 | No booking without a charge or cancellation | M1 |
| ADM-19 | Add specs | P1 | 1/2/3 | — | M4 |

---

## AUTH: identity and access

### What we have

| ID | Capability | Current, with evidence | Status |
|---|---|---|---|
| AUTH-01 | Customer identity | JwtBearer + session BFF (`Customers/CustomersModule.cs`, `CustomerSessions.cs`); ADR 0008 Proposed | Insufficiently verified |
| AUTH-02 | Staff identity with MFA | `Access/AccessModule.cs` (`ShowsMfa`), `StaffSessions.cs`; `StaffSessionTests` | Insufficiently verified |
| AUTH-03 | Permission catalogue and policies | `Access.Contracts/StaffPermissions.cs`; `EndpointAuthorizationTests`; `AdminOperationsEndpointTests` (15-row matrix) | Verified |
| AUTH-04 | Customer ownership (IDOR) | `CustomerOrderEndpointTests`, `OrderTravellerEndpointTests`, `CustomerSessionTests.One_customers_session_never_reaches...` | Verified |
| AUTH-05 | Maker-checker on role grants | `Access/Application/RoleChangeHandlers.cs`; `AccessRoleGrantTests` | Verified |
| AUTH-06 | Bootstrap role assignment auditing | `Access:RoleAssignments`, not audited by the app | Partial |
| AUTH-07 | Staff emergency lock | Disabling an Entra account leaves the session alive for up to 8 h; revocation needs a second admin | Not implemented |
| AUTH-08 | Development-only sign-in shortcuts | Mapped only in Development; startup refuses them elsewhere (progress row 18) | Verified |
| AUTH-09 | Production endpoint gate | `Api/Program.cs:159-178` maps everything only in Development, by design until hosting | Not implemented |

### What to do

| ID | Missing / recommended work | Pri | Effort | Done when | Milestone |
|---|---|---|---|---|---|
| AUTH-01 | Tenant (or alternative IdP with FR/AR pages), federated sign-out, accept ADR 0008 | P0 | 3/5/8 | Staging sign-in with the real tenant; sign-out ends the IdP session | M2 |
| AUTH-02 | Workforce tenant, Conditional Access MFA, confirm the claim shape (`amr`/`acrs`) | P0 | in AUTH-01 | Staging staff sign-in with MFA | M2 |
| AUTH-03 | Extend the matrix to new endpoints | P0 | ongoing | Matrix row for each new endpoint | ongoing |
| AUTH-04 | Add a cross-customer test for `GET /api/v1/orders` | P1 | 0.5/1/1 | — | M1 |
| AUTH-05 | — | — | — | — | — |
| AUTH-06 | Log the bootstrap set at startup; runbook | P1 | 0.5/1/2 | Bootstrap visible in audit | M2 |
| AUTH-07 | Audited single-person lock; correct runbook line 43 | P1 | 1/2/3 | Locked staff are refused on the next request | M2 |
| AUTH-08 | — | — | — | — | — |
| AUTH-09 | Widen to an allow-list per environment with provider composition; extend tests | P0 | 2/3/5 | Staging serves the journeys; tests cover each environment | M2 |

---

## FLT: flight supplier (Amadeus)

### What we have

| ID | Capability | Current, with evidence | Status |
|---|---|---|---|
| FLT-01 | Search and price re-check | `Integrations/Flights/Integrations.Flights.Amadeus` (MappedFromDocumentation; Self-Service REST) | External |
| FLT-02 | Booking (PNR) and lookup | `AmadeusFlightProvider.cs:84-88` NotImplemented | External |
| FLT-03 | Ticketing and fulfilment | `Ticketing` → `Fulfilled` / `FulfilmentFailed`, capture only on issue, the `orders.watch-ticketing` job, mock scenarios; F-16, F-18, F-19 Done (ADR 0036). Real supplier mapping waits for Amadeus | Implemented (mock) |
| FLT-04 | Supplier cancellation and void | `CancelBookingAsync` on the port and mock (cancel, void the same day, refund later), used to cancel a failed ticketing (F-45, ADR 0036) and by staff to cancel a flight in the refund flow: `CancellationPending`, the refund computed from what the supplier states, and the supplier's refund quote (ADR 0037, F-40 to F-42, F-46 to F-49). Waits for the Amadeus sandbox (FLT-08) | Implemented with the mock |
| FLT-05 | Supplier error codes and offer validity | Codes recorded, not mapped (R12/R13) | External |
| FLT-06 | Schedule changes | none | Not implemented |
| FLT-07 | Supplier traffic redaction | Batch 5 (ADR 0040, F-81): `SupplierRedaction` and `RedactedText` (BuildingBlocks), `SupplierHttp` redacts every failure description, `RemoveAllLoggers()` on the Amadeus, Duffel and Stripe clients, architecture tests against untyped or free-text supplier logging, contract-suite log assertions. Deferred: a supplier-call capture store (retention TBD) | Done (capture store deferred) |
| FLT-08 | Commercial: contract, Office ID, ticketing party, BSP | ADR 0019 R1–R4 open | External |

### What to do

| ID | Missing / recommended work | Pri | Effort | Done when | Milestone |
|---|---|---|---|---|---|
| FLT-01 | Re-map to the Enterprise API offered (Architecture review 2) | P0 | in FLT-02 | Sandbox contract suite green | M3 |
| FLT-02 | Booking ADR (persist PNR id before returning; our reference in the PNR); implement; SandboxVerified | P0 | 25/45/80 (FLT-01..05) | Sandbox booking + lookup + reconciliation pass the contract suite | M3 |
| FLT-03 | Ticketing states, deadline watch, capture on issue (Architecture review 3); mock scenarios | P0 | 8/12/20 | Ticket failure never leaves a capture without a ticket (test) | M1–M3 |
| FLT-04 | Add `CancelAsync`/retrieve cancellation; CancellationPending; refund quote | P0 | 10/15/25 | Sandbox cancel before ticketing; refund computed, not typed | M3 |
| FLT-05 | Confirm in the sandbox | P0 | in FLT-02 | Codes mapped with tests | M3 |
| FLT-06 | Supplier queue or notification handling; customer notice | P1 | 5/8/12 | Customer notified of a change | Prod |
| FLT-07 | Redaction layer before any request/response capture | P0 | 1/2/3 | No PII in supplier logs (test) | M3 |
| FLT-08 | Client contracts with Amadeus Tunisie; ticketing via IATA/consolidator | P0 | — | Credentials in the vault | M3 |

FLT-01 to FLT-05 depend on FLT-08. FLT-03 and FLT-04 also depend on the ticketing party.

---

## HTL: hotel supplier (phase 2)

### What we have

| ID | Capability | Current, with evidence | Status |
|---|---|---|---|
| HTL-01 | Real hotel supplier | `Integrations.Hotels.Mock` only | External |
| HTL-02 | Hotel cancellation at the supplier | No cancel in `IHotelProvider` | Not implemented |
| HTL-03 | Hotel content | none | Not implemented |
| HTL-04 | Multi-room | One room in the port | Not implemented |

### What to do

| ID | Missing / recommended work | Depends on | Pri | Effort | Done when | Milestone |
|---|---|---|---|---|---|---|
| HTL-01 | Choose a supplier (Hotelbeds has public docs); adapter; certification | contract | P1 | 15/25/40 | Certification passed | Post |
| HTL-02 | Add a cancel port operation | HTL-01 | P1 | in HTL-01 | Sandbox cancel | Post |
| HTL-03 | Content API: photos, amenities, IANA zone | HTL-01 | P1 | in CUS-08 | — | Post |
| HTL-04 | Port and UI extension | — | P2 | 4/6/10 | — | Post |

---

## PAY: payments

### What we have

| ID | Capability | Current, with evidence | Status |
|---|---|---|---|
| PAY-01 | Tunisian gateway | Mock and Stripe adapters only; `IPaymentProvider` has no redirect entry mode (deferred to the gateway ADR, ADR 0039 §4) | External |
| PAY-02 | Authorize, capture, void, refund safety | `PaymentAttemptReconciliation.cs`, `Refunds.cs`; F-20..38 tests | Verified (mock) |
| PAY-03 | Webhooks | `IPaymentNotifications`; Stripe only; dedupe by event id; raw event not stored | Partial |
| PAY-04 | TND minor units | ISO exponent end to end (ADR 0010, 0039): `IPaymentProvider.CanCharge` (fail closed), `StripeAmounts` (never rounds; 3-decimal step of 10), the mock exact to the exponent; checkout 422 `payment-not-available` before any attempt; `GET /api/v1/payments/entry` lists currencies with their digits; customer-web `minorUnits(amount, digits)` and pay disabled for an unlisted currency; F-29 Done. Rounding TND totals: Q21 | Implemented |
| PAY-05 | Fail-closed Production composition | `PaymentProviderComposition.cs`: exactly one production-ready provider outside Development and Staging, manual capture required everywhere (`SupportsManualCapture`, fail closed); Api and Worker host tests; F-69 Done. Sale-only gateways: Q19 | Implemented |
| PAY-06 | Hold lifetime and expiry policy | 7-day placeholder; F-24 partial | External |
| PAY-07 | Abandoned "payment pending" | Hold released only at offer expiry; no notice | Partial |
| PAY-08 | Payment method coverage | Card only | Business decision |
| PAY-09 | Stripe for an international entity | Adapter exists (test only) | N/A (pilot) |

### What to do

| ID | Missing / recommended work | Depends on | Pri | Effort | Done when | Milestone |
|---|---|---|---|---|---|---|
| PAY-01 | Supersede ADR 0006 (Architecture review 1); hosted-redirect entry mode (deferred until the gateway is chosen, ADR 0039 §4; no code yet); adapter (Flouci or ClicToPay); persist provider id before redirect; return page; contract suite | merchant contract | P0 | 10/16/25 | Sandbox: authorize → capture/void → refund; webhook verified; contract suite green | M3 |
| PAY-02 | Re-verify against the gateway sandbox | PAY-01 | P0 | in PAY-01 | Same failure tests against the sandbox | M3 |
| PAY-03 | Gateway webhook or polling; decide on storing raw events | PAY-01 | P0 | in PAY-01 | Duplicates and out-of-order delivery are safe | M3 |
| PAY-04 | ADR 0010 rule per currency exponent; fix and tests | — | P0 | 1/1/2 | 3-decimal amounts exact end to end | M1 |
| PAY-05 | Require exactly one provider in Production; host test | — | P0 | 0.5/1/1 | Startup fails without a provider | M1 |
| PAY-06 | Confirm with the gateway; set alert thresholds | gateway | P0 | 1/2/3 | Expiry alerts fire before the lapse | M3 |
| PAY-07 | Notice and earlier release policy | business rule | P1 | 2/3/5 | Customer told; hold released | M4 |
| PAY-08 | Decide wallets, e-Dinar and local cards per gateway | client | P1 | — | — | M3 |
| PAY-09 | Keep; revisit if an international entity is created | Q14 | P3 | — | — | — |

---

## NTF: notifications and documents

### What we have

| ID | Capability | Current, with evidence | Status |
|---|---|---|---|
| NTF-01 | Email delivery | `RecordingEmailSender` only (`Worker/WorkerComposition.cs:46`); ADR 0024 | Not implemented |
| NTF-02 | Templates in FR/AR/EN | English notices | Not implemented |
| NTF-03 | E-ticket and itinerary document | See CUS-16 | Done for customers (batch 4: the e-ticket email and the HTML itinerary; C5: the PDF, attached and resent, ADR 0053) |
| NTF-04 | SMS or WhatsApp | none | Business decision |

### What to do

| ID | Missing / recommended work | Pri | Effort | Done when | Milestone |
|---|---|---|---|---|---|
| NTF-01 | Provider ADR + adapter; fail startup in Production without one; domain authentication (SPF, DKIM, DMARC) | P0 | 2/4/6 | Staging sends real email | M2 |
| NTF-02 | Localised templates; legal footer | P0 | 2/3/5 | Each notice in all languages | M4 |
| NTF-03 | — | P0 | in CUS-16 | — | M4 |
| NTF-04 | Optional after the pilot | P2 | 3/5/8 | — | Post |

---

## L10N: localization

### What we have

| ID | Capability | Current, with evidence | Status |
|---|---|---|---|
| L10N-01 | i18n framework | Hard-coded English everywhere | Not implemented |
| L10N-02 | French translation | none | Not implemented |
| L10N-03 | Arabic with RTL | CSS uses logical properties; "→" hard-coded; no Arabic font; calendar keys unchecked in RTL | Not implemented |
| L10N-04 | Locale formats | `en-GB` constants (`cw/display-locale.ts`, `aw/shared/money.ts`) | Partial |
| L10N-05 | TND display | 3 decimals displayed correctly; admin `shared/money.spec.ts` and customer-web specs assert "TND …" strings (progress row 34) | Verified |
| L10N-06 | Time zones | Airport-local flight times; admin shows UTC | Insufficiently verified |

### What to do

| ID | Missing / recommended work | Pri | Effort | Done when | Milestone |
|---|---|---|---|---|---|
| L10N-01 | `@angular/localize` (built in, no new runtime dependency) or an ADR for an alternative; extract the UI strings (about 500, **[Assume]**); locale routing for SSR | P0 | 5/7/10 | Locale switch on every page | M1 |
| L10N-02 | Professional translation + review | P0 | 2/3/5 + vendor | Client sign-off | M4 |
| L10N-03 | `dir` switching; Arabic-capable font; mirrored icons; axe in RTL | P0 | 4/7/11 | RTL passes axe and visual review | M4 |
| L10N-04 | Locale-driven formatting | P0 | in L10N-01 | Dates and numbers follow the locale | M1 |
| L10N-05 | — | — | — | — | — |
| L10N-06 | Africa/Tunis for admin display (optional) | P2 | 1/1/2 | — | Post |

---

## CMP: compliance engineering

All CMP rows are **Not implemented** today. Most need counsel first; every row is P0 for the pilot unless stated.

| ID | Capability | Needs | Pri | Effort | Done when | Milestone |
|---|---|---|---|---|---|---|
| CMP-01 | INPDP declaration and transfer authorisation inputs | Processing inventory and data-flow map from engineering | P0 | 2/3/5 | Filing submitted by the client | M2 |
| CMP-02 | Consent and terms acceptance evidence | Store the terms version and acceptance time per order; separate marketing opt-in | P0 | 2/3/5 | Evidence exportable. **Deferred (batch 7):** an acceptance record must name a versioned, approved text, so recording acceptance of a draft would evidence consent to nothing; the orders column, migration and contract change are built with the approved texts in one change, once counsel answers Q25 (one text or several, FR/AR, withdrawal wording R-12, BIZ-04) | M4 |
| CMP-03 | Data-subject requests | Access export, rectification, objection workflow (staff tool) | P0 | 3/5/8 | A request is fulfilled within the policy. Includes an audited staff erasure of account data (`customers.Profiles`, `customers.SavedTravellers`, ADR 0051) under a personal-data permission; until then the runbook sends the customer to `/account` and forbids manual deletes (C1 review) | M4 |
| CMP-04 | Children's data | Counsel's opinion on art. 28; implement the agreed basis | P0 | 1/2/4 | Counsel sign-off | M4 |
| CMP-05 | Destruction process | Counsel on art. 45; document the purge evidence | P1 | 1/2/3 | Purge evidence report | Prod |
| CMP-06 | Security audit (ANCS / 2007 arrêté) | External auditor; remediation | P0 | in QA-04 | Audit report | Pilot |
| CMP-07 | Launch notification to the ministry | Client files, with the URL | P0 | — | Evidence | Pilot |

---

## PLT: platform, security and operations

| ID | Capability | Current, with evidence | Status | Missing / recommended work | Pri | Effort | Milestone |
|---|---|---|---|---|---|---|---|
| PLT-01 | Hosting and infrastructure as code | none (no bicep, tf or Dockerfile) | Business decision | Decide hosting (Architecture review 4); IaC for Staging and Production; containers | P0 | 8/12/20 | M2 |
| PLT-02 | Deployment pipeline with migrations | CI only; migrations never at startup | Not implemented | CD with idempotent migration scripts per module, approvals, rollback | P0 | in PLT-01 | M2 |
| PLT-03 | Secrets in a vault | No Key Vault provider; KEK in configuration | Partial | Vault + managed identity; KEK wrapped by a vault key; rotation runbook | P0 | 2/4/6 | M2 |
| PLT-04 | Session key ring | Ephemeral | Not implemented | Persisted, protected key ring (ADR) | P0 | 1/2/3 | M2 |
| PLT-05 | Identity tenants | none | External | See AUTH-01/02 | P0 | 3/5/8 | M2 |
| PLT-06 | Frontend security headers | `cw/../server.ts` none; admin depends on hosting | Not implemented | CSP (nonce), HSTS, frame-ancestors, nosniff; `allowedHosts`; CI check | P0 | 2/3/5 | M1 |
| PLT-07 | Distributed rate limit / WAF | In memory per instance (`Api/ApiRateLimiting.cs`) | Partial | Edge WAF rules or a distributed limiter; Q10 values | P1 | 2/3/5 | M2 |
| PLT-08 | Readiness, heartbeat, alerts | `/health` liveness only; alerts are log events | Partial | DB readiness per module; Worker heartbeat; alert rules as code for the 7+ conditions; fail Production start without an exporter | P0 | 3/5/8 + 3/5/8 | M1–M2 |
| PLT-09 | Backup and disaster recovery | RPO/RTO TBD (`docs/requirements/non-functional.md`) | Business decision | Point-in-time restore, long-term retention; DR runbook; drill | P0 | 2/3/5 | M2 |
| PLT-10 | Audit tamper resistance | Convention only | Partial | DB permissions or ledger; export | P1 | 1/2/4 | M2 |
| PLT-11 | Vulnerability gate and SBOM | Dependabot only | Partial | Package audit in CI; SBOM | P1 | 0.5/1/2 | M1 |
| PLT-12 | Load and capacity | none | Not implemented | Load test search and checkout; check look-to-book | P1 | 3/5/8 | M4 |
| PLT-13 | Runbooks for incidents | 10 runbooks; missing outage, deploy/rollback, DR, key rotation, incident | Partial | Write the missing ones | P0 | 3/5/8 | M4 |
| PLT-14 | Staging fidelity | Mock bookings per process (`Integrations.Flights.Mock`) | Partial | Shared mock booking state (like ADR 0032), or rely on supplier sandboxes in Staging | P1 | 2/3/5 | M2 |
| PLT-15 | Documentation drift | See assessment §9.3 | Partial | Correct `CLAUDE.md`, lifecycle docs, failure catalog statuses, staff-access runbook | P0 | 1/2/3 | M1 |

---

## QA: quality and testing

| ID | Capability | Current, with evidence | Status | Missing / recommended work | Pri | Effort | Milestone |
|---|---|---|---|---|---|---|---|
| QA-01 | Unit, integration, contract and architecture tests | ~835 backend test methods; 128 frontend unit; CI green 2026-10-10 | Verified | Keep; add tests per new feature | — | ongoing | — |
| QA-02 | E2E coverage gaps | No E2E for trips, cancellation, refunds (admin), legal hold, payment review, 3DS, timeout | Partial | Add journeys | P0 | 4/6/9 | M4 |
| QA-03 | Failure catalog status vocabulary | 49 rows, prose statuses | Partial | Normalise statuses; add F-16, F-17, F-25 tests | P0 | 1/2/3 | M1 |
| QA-04 | Penetration test, DAST | SAST (CodeQL) only | Not implemented | DAST baseline in CI; external penetration test before the pilot; fix Critical/High | P0 | 3/5/10 (fixes) | M4 |
| QA-05 | UAT | none | Not implemented | UAT scripts, sessions, defect triage | P0 | 10/15/25 | M4 |
| QA-06 | Sandbox contract runs | `SupplierSandboxContractTests` skipped without credentials | External | Run in CI with vault-held sandbox credentials | P0 | in FLT/PAY | M3 |

---

## Suggested implementation order (summary)

The full sequencing is in the [roadmap](ota-delivery-roadmap.md).

1. **M1** (no external dependencies):
   - PAY-04, PAY-05, ADM-17, ADM-18;
   - FLT-03 domain states (with mock);
   - BIZ-03 + CUS-06;
   - L10N-01/04;
   - PLT-06, PLT-08 (code part), PLT-11, PLT-15;
   - QA-03, AUTH-04;
   - ADRs for Architecture reviews 1–4.
2. **M2:**
   - PLT-01..05, PLT-07, PLT-09, PLT-10, PLT-14;
   - AUTH-01/02/06/07/09;
   - NTF-01;
   - CMP-01.
3. **M3:**
   - PAY-01..03, PAY-06;
   - FLT-01..05, FLT-07;
   - ADM-16, QA-06.
4. **M4:**
   - CUS-03, 09, 15–19, 23, 24, 29;
   - ADM-08..14;
   - L10N-02/03, NTF-02;
   - CMP-02..04;
   - PLT-12/13;
   - QA-02, 04, 05;
   - BIZ-04, 05, 08, 09.
5. **Pilot:** BIZ-01, BIZ-10, CMP-06/07, ADM-05.
6. **Post:** HTL-*, CUS-02/20/22/26, BIZ-06/07, ADM-15, FLT-06, NTF-04.
