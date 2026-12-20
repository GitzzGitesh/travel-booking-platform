# OTA production readiness and delivery assessment

**Status:** assessment, version 1 (2026-10-11). This is a forecast and an evidence record, not a commitment and not legal advice.
**Audience:** the client and business owner (sections 1, 11–17), and engineering (all sections).
**Companion documents:**
- [Requirements and gap backlog](ota-requirements-gap-backlog.md): every requirement with its evidence, status, effort and acceptance criteria.
- [Delivery roadmap and client demo](ota-delivery-roadmap.md): demo script, milestones, week-by-week forecast and decision deadlines.

**Evidence labels used throughout:**

| Label | Meaning |
|---|---|
| **[Code]** | Verified by reading the implementation (file paths given) |
| **[Test]** | A test exists for it (named), and the suite passed in CI or locally where stated |
| **[Run]** | Observed by running the application in this assessment |
| **[Research]** | External source (linked in section 18) |
| **[Rec]** | Engineering recommendation |
| **[Assume]** | Assumption |
| **[Decision]** | Unresolved decision |
| **[Unverified]** | Could not be verified; the evidence needed is named |

---

## 1. Executive summary

### Where we stand
The platform is a **well-engineered booking core running entirely on simulated suppliers and payments**:
- Flight and hotel search, selection, price re-checks, traveller entry, payment authorization, supplier booking, payment capture, cancellation requests and staff-approved refunds work end to end.
- They run against deterministic mock providers **[Run][Test]**.
- The money-safety design is careful, tested and above typical early-stage quality **[Code][Test]**:
  - authorize, then book, then capture;
  - unknown outcomes reconciled, never retried blindly;
  - idempotency enforced by database constraints;
  - maker-checker approval on refunds and staff access.
- About 835 backend test methods, 128 frontend unit tests and Playwright journeys with accessibility checks run in CI, which is green on `main` (2026-10-10) **[Test]**.

**It is not yet a product that can take a real booking.** Every customer and staff endpoint is switched on only in the Development environment, by design (`src/backend/Hosts/Api/Program.cs:159-178`) **[Code]**. Beyond that gate, several things are missing:
- there is no real airline or hotel supplier connection;
- there is no payment provider that can serve a Tunisian business;
- there is no hosting, deployment, email delivery or production identity;
- several operational and legal capabilities that a real OTA needs do not exist yet.

### Traffic-light summary

| Area | State | One-line reason |
|---|---|---|
| Booking and payment core logic | 🟢 Strong | Tested state machines, idempotency, reconciliation, maker-checker |
| Customer journey (flights) | 🟡 Functional MVP | Works on mocks. Missing: price breakdown, airport autocomplete, legal pages, e-ticket, account area |
| Customer journey (hotels) | 🟡 Thin | Works on mocks only. No photos, filters or multi-room. No real supplier |
| Admin / operations | 🟡 Workflows only | Queues, order detail, refunds and access are good. No dashboard, reports, configuration or customer search |
| Flight supplier (Amadeus) | 🔴 Blocked | Search and price re-check only, mapped from documentation. **No booking.** The Self-Service product the adapter targets is reported closed, and it never allowed Tunisian bookings |
| Hotel supplier | 🔴 Not started | Mock only; no supplier chosen |
| Payments for Tunisia | 🔴 Blocked by design conflict | The accepted design (ADR 0006) is Stripe, which does not serve Tunisia. A Tunisian gateway needs a new entry mode and possibly a lifecycle change |
| Ticketing / fulfilment | 🔴 Not modelled | Capture happens on booking confirmation, with no ticket-issued step |
| Hosting, deployment, DR, alerting | 🔴 None | No infrastructure as code, pipeline, backups, alert rules or email sender |
| Identity (customer and staff) | 🟡 Built, untested for real | Code complete and tested with synthetic tokens; no tenant provisioned |
| Tunisian legal compliance | 🔴 Not started | The data-transfer authorisation (INPDP), travel-agency online-sales rules, e-invoicing and the security audit all need counsel and work |
| Localization (FR/AR, RTL) | 🔴 Not started | English only, no i18n framework (the CSS is RTL-ready) |

### The answer to "when?" (forecast, one developer)
Assumptions:
- planning start 2026-10-12;
- one developer working in the current AI-assisted mode;
- the client answers decisions on time;
- supplier and payment contracts proceed in parallel.

Full assumptions are in section 13.

| Milestone | What it means | Earliest | Likely | Late |
|---|---|---|---|---|
| **A. Client demo** | Mock-backed journeys across both apps | **Now** (with limitations); polished in about 2–3 working days | 1 week | 2 weeks |
| **B. Controlled pilot (MVP)** | Flights only, Tunisian customers, TND card payments, a real Amadeus booking through Enterprise or a consolidator, FR + AR + EN, hosted, monitored, legally cleared | ~6 months (Apr 2027) | **~9–10 months (Jul–Aug 2027)** | 12+ months (Oct 2027+) |
| **C. Full production** | Hotels with a real supplier, full admin back-office, financial reconciliation, DR drills, pen-test, scale-out | +~2.5 months after pilot | **~12–13 months (Oct–Nov 2027)** | 18 months |

The critical path is **external**, not engineering:
1. a commercial agreement and API access with Amadeus (Enterprise, through Amadeus Tunisie) plus a ticketing arrangement (IATA accreditation or consolidator);
2. a Tunisian payment-gateway merchant contract;
3. INPDP authorisation for data processing and transfers abroad;
4. the hosting decision.

**[Assume]** If these start in the next two weeks, the likely pilot date holds. Each month of delay moves the pilot by about a month.

### The most serious blockers (beyond "connect Amadeus and payments")
1. **The payment design conflicts with the market.** ADR 0006 (Stripe) cannot serve a Tunisian merchant. Exchange control limits Tunisian residents paying abroad. Of the gateways reviewed (Flouci, ClicToPay, Konnect, Paymee), only Flouci publicly documents authorize-then-capture **[Research]**. *Architecture review in section 9.1.*
2. **The flight supplier path changed.** Amadeus Self-Service, which the adapter and ADR 0019 assume, is **reported decommissioned on 17 July 2026**, and Self-Service never offered booking to companies in Tunisia **[Research]**. The realistic route is Amadeus Enterprise through Amadeus Tunisie, with an Office ID, plus IATA or consolidator ticketing.
3. **No ticketing step.** Money is captured when a reservation (PNR) is confirmed, not when tickets are issued (`Order.cs`, F-16 Planned) **[Code]**.
4. **Tunisian data-protection law.** Law 2004-63 requires INPDP authorisation for **every** transfer of personal data abroad. That covers cloud hosting outside Tunisia and passenger data sent to foreign airlines or GDS. Silence after one month means refusal. The law also has nationality conditions for processors and special rules for children's data **[Research]**.
5. **Nothing is deployable.** There is no hosting, infrastructure as code, deployment pipeline, persisted session keys, Key Vault wiring, alerting, backups, email provider or production identity tenants **[Code]**.
6. **Operational gaps that can lose money silently:**
   - a booking found after the payment hold was released is only logged (`BookingOrchestrator.cs:314-318`);
   - outbox events stop after 10 failures with no replay tool (`BackgroundProcessing.cs:103`);
   - every alert is only a log entry **[Code]**.

### Decisions needed now (top five)
Full register in section 15.
1. The legal entity, its travel-agency licence (category A or B) and whether it is IATA-accredited.
2. The payment gateway (recommended shortlist: Flouci, then ClicToPay through the client's bank).
3. The Amadeus contract route (Enterprise through Amadeus Tunisie) and the ticketing party.
4. The hosting location: in Tunisia, or abroad with INPDP authorisation.
5. Launch scope: flights only for the pilot (recommended), languages, and fees and markups.

---

## 2. Product scope and business assumptions

### What exists in the repository
- **Recorded scope:** `docs/requirements/product-scope.md` (draft) envisages flights and hotels, accounts, payments, cancellations and refunds, notifications and an operations portal. B2B agents, loyalty, cars, insurance and native apps are out of scope.
- **Recorded decisions:** `docs/requirements/open-questions.md`, Q1–Q16. Many were made by engineering under delegated authority on 2026-10-02 and 2026-10-05, and marked revisitable.

| # | Recorded decision |
|---|---|
| Q1 | We are merchant of record for flights. Hotels were later built under ADR 0030 |
| Q2 | Markets: worldwide, including Tunisia |
| Q5 | Charge in USD/EUR/GBP; TND only after confirmation |
| Q6 | Amadeus first |
| Q8 | Sign-in is required to book |
| Q9 | Retention rules |
| Q10 | Fraud limits |
| Q11 | Refunds with maker-checker |
| Q12 | Email support |
| Q13 | No group or child-only bookings online |
| Q14 | Merchant entity: **open** |

### What this assessment assumes
Each assumption is for the client to confirm.

| # | Assumption | Basis | Effect if wrong |
|---|---|---|---|
| A1 | **Tunisia is the primary market:** Tunisian residents, paying in TND | Client brief (2026-10-10); user decision for this assessment | If the market is international, Stripe (ADR 0006) stays viable through a foreign entity |
| A2 | The operating company is Tunisian and will hold (or partner with the holder of) a category A or B travel-agency licence | Required for online travel sales in Tunisia (arrêté of 9 Aug 2007) **[Research]** | Without a licence the platform cannot legally sell |
| A3 | We stay merchant of record for flights (Q1) | Recorded decision | A pure agency model would remove payment capture and change the whole money flow |
| A4 | **Pilot scope = flights only** (one-way and return, all cabins, 1–9 passengers) | Recommendation; hotels need a separate supplier contract and certification | Adding hotels to the pilot adds about 2–3 months |
| A5 | Customers must sign in to book (Q8) | Recorded decision | Guest checkout would need retrieval by reference, email and code |
| A6 | One developer, assisted by Claude; the client reviews releases (Q4) | Recorded; user decision 2026-10-10 | Estimates scale roughly linearly with capacity on the engineering part only |
| A7 | Support at launch is email plus phone during business hours, by the client's staff | Q12 plus the Tunisian market norm **[Assume]** | Chat or WhatsApp would add integration work |

### Benchmarks
MakeMyTrip, EaseMyTrip and Goibibo serve as **functional** benchmarks. The capabilities a Tunisian customer will expect from them, and our coverage:

| Capability | Coverage |
|---|---|
| Airport and city autocomplete | Missing |
| Fare calendar | Missing |
| Fare breakdown | API only, not shown |
| Baggage and fare rules | Partial |
| Filters | Partial |
| Wallet and local cards | Missing |
| E-ticket by email and download | Missing |
| My trips | Basic |
| Self-service cancellation with refund quote | Request only |
| Refund tracking | Missing |
| Offers and promo codes | Missing |
| Customer support entry points | Missing |
| French and Arabic | Missing |

Pilot-level coverage is defined in section 12; full benchmark parity is not a launch requirement.

---

## 3. Current architecture and application overview

```mermaid
flowchart LR
  subgraph Browser
    CW[customer-web<br/>Angular SSR]
    AW[admin-web<br/>Angular SPA]
  end
  subgraph Api["Api host (.NET 10)"]
    F[Flights]
    H[Hotels]
    O[Orders<br/>Order aggregate, timeline,<br/>refund cases]
    P[Payments<br/>attempts, refunds,<br/>webhooks]
    C[Customers<br/>accounts, travellers,<br/>encrypted documents]
    A[Access<br/>staff roles, audit]
  end
  subgraph Worker["Worker host"]
    J[Outbox dispatch, booking and payment reconciliation,<br/>capture, void, refunds, expiry, purge, notices]
    N[Notifications]
  end
  DB[(SQL Server<br/>one schema per module)]
  CW -->|cookie session BFF| Api
  AW -->|staff cookie BFF| Api
  Api --> DB
  Worker --> DB
  F -.->|IFlightProvider| FS[Mock / Amadeus*]
  H -.->|IHotelProvider| HS[Mock only]
  P -.->|IPaymentProvider| PS[Mock / Stripe test*]
  N -.->|IEmailSender| E[Recording sender only]
```

\* Not production-ready: Amadeus has no booking; Stripe accepts test keys only.

**Key facts [Code]:**
- **Modular monolith** (ADR 0002). Two hosts, Api and Worker. Modules communicate through `*.Contracts` and an SQL transactional outbox (ADR 0007). Architecture tests enforce the boundaries (29 test methods).
- **Data:** SQL Server, one schema per module: `flights`, `hotels`, `orders`, `payments`, `customers`, `notifications`, `access`, plus `paymentsmock` in Development and Staging. Migrations are never applied at startup.
- **Frontend:** one Angular workspace with `customer-web` (SSR, 4 routes) and `admin-web` (SPA, 9 routes). Both use only OpenAPI-generated clients (ADR 0013).
- **Identity:**
  - customers: cookie session BFF over Entra External ID (ADR 0028);
  - staff: cookie BFF over Entra ID with MFA (ADR 0023);
  - permissions are app-defined (ADR 0022);
  - ADR 0008 is still **Proposed**, and no tenant exists.
- **Observability:** OpenTelemetry (ADR 0031). It exports nothing unless an exporter is configured.
- **Environment gating:**
  - in Staging and Production the Api exposes only `/health`, `GET /api/v1/payments/entry` and the webhook (when a notifying provider is composed);
  - mock suppliers and payments compose only in Development and Staging;
  - CI runs E2E against Development.
- **CI:** build (warnings are errors), format, all tests, API-contract drift and breaking-change check, frontend builds and checks, Playwright E2E with axe, gitleaks, CodeQL, Dependabot. There is **no deployment job**.

---

## 4. End-to-end business requirements

Status against what a Tunisian OTA must be able to do as a business. Detail and IDs are in the backlog (`BIZ-*`).

| Capability | Production expectation | Today | Who supplies it |
|---|---|---|---|
| Legal operating basis | Licensed agency (cat. A/B), ONTT obligations, notification to the ministry before launch, periodic IT audit | Not addressed | **Client + counsel** |
| Product scope | Flights (pilot), hotels (phase 2) | Both built on mocks | Client confirms |
| Revenue model | Markup and/or service fee per booking, supplier commissions, gateway costs | **No markup or fee model**: price = supplier price | **Client** sets rates; engineering builds a configurable fee/markup engine with maker-checker |
| Pricing responsibility | Server-side price, re-check before payment, explicit price-change acceptance | **Done** (F-01/02/03) **[Test]** | — |
| Booking confirmation responsibility | Booked, then ticketed, then customer told; unknown outcomes reconciled | Booked + reconciled; **ticketing not modelled** | Engineering |
| Cancellation, refund and change policy | Per fare rules or supplier terms, plus agency fee; customer sees a quote; legally required withdrawal rules | Request only; staff type the supplier refund; hotel refunds from snapshotted terms; **no changes or exchanges** | **Client** policy + **counsel** (10-working-day withdrawal right, section 8) + engineering |
| Payment collection | TND cards (CIB/e-Dinar, Visa/Mastercard), 3-D Secure | Mock + Stripe test only | Client contract with gateway; engineering adapter |
| Reconciliation and settlement | Daily match of captures and refunds to gateway settlement; supplier/BSP statements to bookings | **None** (booking/payment state reconciliation only) | Engineering + finance |
| Disputes and chargebacks | Track, respond, evidence | **None** | Engineering + finance procedure |
| Invoicing and tax | E-invoice (TTN El Fatoora) where applicable, VAT on fees, receipts | **None** | **Tax adviser** + engineering |
| Customer communication | Confirmation, e-ticket, changes, refund updates; FR/AR | Notices built; **recording sender only**, English | Engineering + email provider |
| Support and escalation | Support mailbox and phone, ticket references, staff tools | Staff tools for queues; customer-facing support entry points missing | Client staff + engineering |
| Staff roles and approvals | Operations, Finance, Privacy, Legal, Administrator; maker-checker | **Done** **[Test]** | Client assigns people |
| Operational monitoring | Alerts on stuck bookings, failed captures, refunds, outbox, supplier errors | Log events only | Engineering |
| Reporting and analytics | Sales, margins, refunds, conversion, supplier performance | **None** | Engineering; client defines KPIs |
| Legal pages and disclosures | Terms (CGV), privacy notice, agency identity and licence, price validity, withdrawal right, languages | **None** | Counsel drafts; engineering publishes |
| Launch and operational ownership | Named owners for on-call, finance, privacy and supplier desk | Not defined | **Client** |

---

## 5. Customer portal requirements (customer-web)

**Routes [Code]:**
- `''`: flight search and results;
- `hotels`;
- `trips`;
- `booking/:orderId`: travellers, payment, confirmation and cancellation.

There is no account, legal, support or 404 page.

| Capability | Status | Evidence / note |
|---|---|---|
| Flight search: one-way and return, cabin, 1–9 passengers with infant and child rules | Implemented, verified on mock | `flight-search-page.ts`; E2E `flight-search.spec.ts` |
| Multi-city | Placeholder ("Soon") | `flight-search-page.html:36` |
| Airport input | Raw IATA code, no autocomplete | Usability blocker for the mass market |
| Results: sort (price, departure, arrival), filters (stops, time, carrier) | Partial | No price or duration filter; carrier codes without names |
| Baggage and fare conditions | Partial | Short summary (`flight-format.ts`); full fare rules not shown |
| Price breakdown (base, taxes, per passenger) | **API provides it, UI does not show it** | `fare.priceBreakdown` is unused |
| Service fee / markup display | Missing | No backend fee model |
| Price-change, expiry and sold-out handling | Implemented and verified | F-01/02/03, unit and E2E tests |
| Hotel search (one room), results, board basis, cancellation terms in local time | Implemented on mock, thin | No photos, map, filters or multi-room |
| Traveller entry and validation; documents only when required | Implemented and verified | Latin letters only; F/M gender only; typed country codes |
| Sign-in, sign-out, session expiry | Implemented; real tenant unverified | Development identity only |
| Order creation (idempotent) | Implemented and verified | `CreateOrderHandler`, unique keys |
| Payment step | Mock test methods (Development/Staging) or Stripe Payment Element (test keys only) | **No Tunisian gateway.** `minorUnits()` assumes 2 decimals, but TND has 3 (`booking/stripe.ts`) |
| Payment states: pending, declined + retry, 3DS action, booking pending, failed | Implemented and verified | `booking-page.ts`; E2E covers decline then retry |
| Confirmation and booking reference | Implemented | Same page; no printable itinerary |
| E-ticket / voucher | **Missing** | No ticket numbers, PDF or resend |
| My trips | Basic list | No upcoming/past split, no route or dates in the list |
| Cancellation request | Implemented (request only) | No quote; staff complete it |
| Refund status | **Missing** | `OrderResponse` has no refund fields |
| Account, profile, saved travellers | Missing | — |
| Legal pages, consent, terms checkbox | **Missing** | Required (section 8) |
| Support and contact, 404 and error pages | Missing | Errors say "contact support" with no link |
| Accessibility | Good | axe WCAG 2.2 AA on E2E journeys; focus management; 360/390/768px checks on flights |
| Localization | **Not started** | English only; `en-GB` constants; no Arabic font |
| Security headers on the SSR server | Missing | `server.ts` sets no CSP or HSTS |

---

## 6. Admin and staff requirements (admin-web)

**Routes [Code]**, each guarded by a permission except the home route:

| Route | Permission |
|---|---|
| order queues and search | `orders.read` |
| order detail: timeline, review outcome, refund panel, legal hold | `orders.read` |
| payment attempt detail and review resolution | `payments.read` |
| attempt-limit reviews | `payments.read` |
| refund approvals | `refunds.approve` |
| cancellation requests | `refunds.request` |
| legal-hold releases | `personal-data.legal-hold.approve` |
| staff access (maker-checker grants) | `access.grants.read` |

| Capability | Status |
|---|---|
| Order queues (ManualReview, PendingConfirmation, Booking) and search by reference or id | Implemented, verified (E2E `operations.spec.ts`) |
| Order detail: items, supplier reference, provider id, timeline, payment link | Implemented |
| Booking review: check with supplier, record outcome | Implemented (ADR 0025) |
| Payment review resolution, refund review resolution | Implemented |
| Refund cases with maker-checker (no self-approval) | Implemented, tested (`RefundCase.cs` SelfApproval; parallel-approval tests) |
| Cancellation request queue, decline with ticket reference | Implemented |
| Legal hold and release with maker-checker | Implemented (ADR 0026) |
| Staff role grants with maker-checker | Implemented, tested (`AccessRoleGrantTests`) |
| Dashboard / KPIs | **Missing** |
| Order filters (date, customer, product, status, supplier), customer search | **Missing** |
| Payments list, settlement and reconciliation views | **Missing** |
| Global audit-log view and export | **Missing** (audit is written per schema; there is no screen) |
| Reports and CSV exports | **Missing** |
| Configuration: markups, fees, promotions, supplier enablement, with maker-checker | **Missing** |
| Supplier health | **Missing** |
| Manual booking or ticketing actions (queue placement, ticket issue, re-issue) | **Missing**: depends on the Amadeus Enterprise/consolidator model |
| Outbox dead-letter replay, "booked after release" queue | **Missing** (section 7) |
| Customer notes and support case linkage | **Missing** |

**Appropriate staff actions.**
- Staff should **not** manage airline inventory. They act on orders:
  - check and record supplier outcomes;
  - cancel at the supplier desk (manual until a cancel API is confirmed, R8);
  - open and approve refunds;
  - resolve payment reviews;
  - manage holds and access.
- Ticketing actions (issue, void within the window) belong in admin **only if** the Amadeus Enterprise contract makes us the ticketing party. With a consolidator, staff track the consolidator's status.

---

## 7. Supplier, booking and payment lifecycle

### 7.1 As implemented (flights; hotels use the same Orders path)

```mermaid
sequenceDiagram
  autonumber
  actor Cu as Customer
  participant W as customer-web
  participant Api as Api (Flights/Orders/Payments/Customers)
  participant DB as SQL (per-module schemas)
  participant Wk as Worker
  participant Sup as Flight supplier (mock today)
  participant PSP as Payment provider (mock today)
  Cu->>W: search
  W->>Api: POST /flights/searches
  Api->>Sup: SearchAsync (idempotent read)
  Api-->>W: offers (cached by searchId, nothing persisted)
  Cu->>W: select offer
  W->>Api: POST /flights/selected-offers
  Api->>DB: flights.SelectedOffers (unique per offer+owner)
  W->>Api: POST revalidations (+ price-acceptances on change)
  Api->>Sup: RevalidateAsync
  Cu->>W: sign in, continue
  W->>Api: POST /orders (Idempotency-Key)
  Api->>DB: orders.Orders + item + timeline (unique customer+key)
  W->>Api: PUT /orders/{id}/travellers (+ document if required)
  Api->>DB: customers.* (documents AES-GCM encrypted)
  W->>Api: POST /orders/{id}/checkout (Idempotency-Key)
  Api->>Sup: revalidate again (price change → customer must accept)
  Api->>DB: payments.PaymentAttempts = Authorizing (before PSP call)
  Api->>PSP: AuthorizeAsync (manual capture, our reference)
  alt authorized exactly the order total
    Api->>DB: order → Booking
    Api->>Sup: BookAsync (our item id as reference)
    alt confirmed
      Api->>DB: item Confirmed + outbox OrderPaymentCaptureRequested
    else refused
      Api->>DB: item Failed + outbox release (void)
    else timeout / unknown
      Api->>DB: item PendingConfirmation
    end
  else declined / action required / unknown
    Api-->>W: Declined / ActionRequired (3DS) / PaymentPending
  end
  Wk->>DB: outbox → Payments inbox
  Wk->>PSP: CaptureAsync once (key attempt:capture) / VoidAsync
  Wk->>Sup: RetrieveBookingAsync for PendingConfirmation (backoff; Failed after 15 min not found; ManualReview after 24 h)
  Wk->>DB: notifications (unique per event) → email sender (recording only)
```

### 7.2 Stage-by-stage responsibilities and guarantees [Code][Test]

| Stage | Owner | Records | Duplicate prevention | On timeout / failure | Customer sees | Staff can |
|---|---|---|---|---|---|---|
| Search | Flights | none (cache) | n/a (read) | 503/502 per provider error | results or "try again" | — |
| Select / re-check | Flights | `SelectedOffers` | unique (search, offer, owner); quote id | F-01 price change, F-02 expired, F-03 sold out | accept new price or search again | — |
| Order | Orders | `Orders`, `FlightOrderItems`, `OrderTimeline` | unique (customer, key); unique selection | — | booking page | view order |
| Travellers | Customers | `TravellerSets`, `Travellers`, `TravelDocuments` | by state; frozen while a payment is live | 503 without encryption key | form and errors | legal hold |
| Authorize | Orders → Payments (ADR 0015) | `PaymentAttempts` (+ events) | unique (order, key); one live attempt per order (filtered unique index) | unknown → lookup by our reference, never re-authorize | declined (generic), 3DS, pending | resolve payment review |
| Book | Orders → Flights (`BookingOrchestrator`) | item status, timeline | supplier reference = item id; only the request that moved the order to Booking sends | unknown → PendingConfirmation → reconciliation | booked, pending, failed (hold released) | review check and outcome |
| **Ticketing** | **not modelled** | `TicketingStatus` set once | — | — | — | — |
| Capture | Worker (outbox → Payments) | attempt Capturing → Captured | inbox per event; key `attempt:capture`; one capture | unknown → lookup; rejected/lapsed → ManualReview + `PaymentCaptureFailed` log | — | resolve review |
| Notify | Notifications | `Notifications` | unique (event, kind) | retry with backoff; `NotificationFailed` after 10 attempts | email (**not sent in any real environment yet**) | — |
| Cancel request | Orders | `CancellationRequests` | unique key; one open per order | — | "request received" | decline, or complete via refund case |
| Cancel at supplier | **manual desk** | `RefundCases` (Cancellation) → item Cancelled | unique (staff, key) | — | email notice | type desk reference and supplier refund |
| Refund | Orders (maker-checker) → Payments | `Refunds` (PK = case id), reserved amount | case id key; rowversion | unknown → lookup; 24 h → ManualReview + `RefundUnresolved` log | "refund sent" / "delayed" (email only) | request, approve, resolve review |

### 7.3 What the current implementation does **not** guarantee
- **Ticket issued before capture:** capture fires on the PNR confirmation. If ticketing then fails, the customer has been charged without a ticket (F-16 Planned).
- **A booking found after failure:** when reconciliation finds a booking after the hold was voided, the code only logs `BookingFoundAfterFailure`. The customer may hold a seat that was never charged, and nobody is queued to act.
- **Outbox give-up:** a capture, void or refund event that fails 10 times is marked failed with only a log entry and no replay. The 48-hour hold-expiry warning is the only safety net.
- **The customer abandons after "payment pending":** nothing books the order, and the hold is released only when the offer expires, without notice.
- **Supplier cancellation:** there is no supplier API call. Flight refund amounts are typed by staff, not computed from fare rules (F-40/41/42 partial).
- **Multi-item orders:** cannot be created. Partial confirmation exists only in the domain (F-17).
- **Financial reconciliation:** there is none. Nothing compares gateway settlement or supplier statements against our records.
- **Alerts:** every "alert" is a log event name with no alert rule.
- **Staging fidelity:** the mock supplier keeps bookings in memory per process, so the Worker's reconciliation cannot see the Api's mock bookings across hosts.

### 7.4 Target lifecycle for the Tunisian pilot [Rec]

```mermaid
flowchart TD
  S[Search / select / re-price] --> O[Order + travellers]
  O --> A{Gateway supports<br/>pre-authorization?}
  A -->|yes, e.g. Flouci| AU[Authorize TND hold]
  A -->|no| PNR1[Create PNR on hold<br/>no ticket] --> CH[Immediate charge] --> TK
  AU --> PNR[Create PNR]
  PNR -->|confirmed| TK[Issue ticket<br/>or consolidator queue]
  PNR -->|refused| V[Void hold]
  PNR -->|unknown| PC[PendingConfirmation → reconcile by stored PNR id]
  TK -->|issued| CAP[Capture] --> N[E-ticket email FR/AR + invoice]
  TK -->|failed / deadline| CX[Cancel PNR, void or refund, alert]
  CAP --> ADM[Admin visibility + daily settlement reconciliation]
```

Two changes to accepted ADRs are implied, each needing its own ADR:
- **capture after ticketing**, not after PNR (amends the ADR 0005/0021 meaning of "confirmed booking");
- if the chosen gateway has no pre-authorization, **PNR-hold → charge → ticket**, with cancel-on-payment-failure.

---

## 8. Tunisia-specific research and regulatory considerations

> **Not legal advice.** The items below come from desk research of legal texts (often consolidated or unofficial copies) and secondary sources, accessed 2026-10-10/11. Each item marked **Counsel** must be confirmed by a qualified Tunisian lawyer, tax adviser or the relevant authority before launch. No item here makes the company compliant.

| # | Area | Finding | Classification | Effect on the application |
|---|---|---|---|---|
| R-1 | Data protection: declaration | Organic Law 2004-63 art. 7: prior declaration to the **INPDP** for every processing; deemed accepted if no objection within 1 month | Legal text (consolidated) [S1] | Client files the declaration before launch; engineering supplies the processing inventory |
| R-2 | **Transfer abroad** | Art. 50–52: transfer only to adequate countries and **INPDP authorisation is required in all cases**. Decree 2007-3004 art. 12: silence for 1 month = **refusal**. Art. 90: penal sanctions | Legal text [S1][S2] | **Hosting outside Tunisia** (for example Azure EU) and **passenger data sent to GDS, airlines or hotels abroad** need authorisation. Decide the hosting location and file early. Potentially critical path |
| R-3 | Nationality condition | Art. 22: the controller's representative and **the processor and its agents** must be Tunisian, resident, with no criminal record | Legal text; **Counsel** on interpretation for cloud processors | May constrain the choice of cloud provider and support staff |
| R-4 | Legal basis and consent | Art. 27: express written consent by default. Art. 29: contract as basis (booking data). Art. 30: **advertising needs express, specific consent**. Art. 47: disclosure to third parties needs consent | Legal text | Consent capture with evidence: terms acceptance at checkout, separate marketing opt-in, notice that data goes to suppliers |
| R-5 | Rights | Art. 32–42: access, rectification, objection (objection suspends processing) | Legal text | A data-subject request process and admin tooling (export, rectify, object) |
| R-6 | **Children** | Art. 28: processing a child's data needs the guardian's consent **and authorisation of the family judge** | Legal text; **Counsel** on how this applies to travel bookings | Child and infant passengers are core to flights; counsel must define a practical basis before launch |
| R-7 | Sensitive data | Art. 14–15: religion and health are prohibited without express consent plus INPDP authorisation | Legal text | Keep meal and assistance requests out of scope (already the case: Q9) |
| R-8 | Destruction | Art. 45: destruction at the end of retention with a bailiff's report and an INPDP expert | Legal text; **Counsel** on applying it to automated purges | Our purge job (ADR 0020) may need a documented, witnessed process |
| R-9 | New data law | Bill no. 095/2025 (132 articles) would replace Law 2004-63; it was reportedly still in committee in 2026 | Secondary | Design for both; review at the pilot gate |
| R-10 | Convention 108 | In force for Tunisia from 1 Nov 2017 | Official (Council of Europe) [S6] | Background for adequacy |
| R-11 | **E-commerce information** | Law 2000-83 art. 25–29: seller identity, steps, price and taxes, payment, cancellation conditions before contract; review and confirm; electronic contract document | Legal text (unofficial translation); **Counsel** | Pre-contract information block, order review step, emailed contract and confirmation |
| R-12 | **Withdrawal right** | Law 2000-83 art. 30: **10 working days** for services with refund within 10 working days; **no explicit exception for fixed-date travel**. Ministerial arrêté of 9 Aug 2007 art. 8: withdrawal up to 10 working days before the booking date, excluding bookings made fewer than 10 days ahead and personalised bookings | Legal text; **Counsel**: how this interacts with non-refundable fares | Potentially major for non-refundable fares and refund liability. Policy and disclosures must be decided with counsel |
| R-13 | **Online travel agency rules** | Arrêté of 9 Aug 2007: only licensed A/B agencies may sell online. The site must show identity, licence category, declaration number, contacts, prices **and how long they remain valid**, payment methods, withdrawal right and refund times, contract languages; printable. Notify the ministry before launch and on URL change; **periodic IT security audit** | Legal text via press reproduction; **Counsel** on current validity | Legal pages, a price-validity display (we have offer expiry), downloadable terms, launch notification |
| R-14 | Agency licence | Decree-law 73-13 as amended by Law 2006-33; Decrees 2006-2215/2216; category A cahier des charges (2006); guarantee bond (reported 50,000 TND for A, 25,000 TND for B) | Legal text citations; amounts secondary | Client prerequisite; amounts to be confirmed with the ONTT |
| R-15 | IATA | Not a legal requirement found; a commercial requirement to issue tickets through BSP (NewGen ISS since 2023). The alternative is a consolidator | Secondary; **Counsel** | Decides who issues tickets (ADR 0019 R4/R7) |
| R-16 | **Foreign exchange** | The dinar is not convertible. Residents' online payments abroad are capped (for example the Carte Technologique Internationale at 1,000 TND/year for individuals). A new exchange code (bill 115/2025) was not adopted as of June 2026 | Official portal + secondary | **Customers pay in TND through Tunisian acquirers.** A foreign Stripe entity is probably not a practical path for Tunisian residents (**Counsel + bank** to confirm) |
| R-17 | Paying foreign suppliers | No current text found on settling GDS, airline or hotel costs abroad in foreign currency | Not found; **Counsel + partner bank** | Affects supplier settlement and FX exposure (Q5) |
| R-18 | Payment institutions | BCT circular 2026-10 (Sept 2026) on payment institutions (TND, in Tunisia); facilitators must partner with a bank (BCT note, Jan 2024) | Secondary | Choose a gateway with confirmed BCT standing; contract via a bank |
| R-19 | **E-invoicing** | Finance Law 2026 art. 53: TTN **El Fatoora** e-invoicing mandatory for VAT-registered service providers from 1 Jan 2026, with qualified signature (ANCE) and TTN reference; B2C applicability not explicit | Secondary (KPMG); **Tax adviser** | Invoice generation and TTN integration may be required for agency fees and commissions |
| R-20 | VAT and stamp duty | Standard 19% (reduced 13% and 7%); the rate on agency fees and commissions was not confirmed; invoice stamp duty changed recently (amount unconfirmed) | Secondary; **Tax adviser** | Fee and invoice model |
| R-21 | Record keeping | At least 10 years for accounting records (Law 96-112) | Secondary | Matches our provisional 10-year financial retention (Q9) |
| R-22 | **Cybersecurity audit** | Decree-law 2023-17 (ANCS): mandatory periodic security audits for classified entities; fines of 50,000–100,000 TND. The 2007 arrêté also requires audits | Secondary; **Counsel** on our classification | Budget an external audit before launch and annually |
| R-23 | Marketing and cookies | Art. 30/42 of Law 2004-63 for advertising consent; draft rule on SMS spam (2017); **no cookie rule found** | Mixed | Consent banner as good practice; marketing opt-in |
| R-24 | Language | No law found requiring Arabic or French for e-commerce contracts; the arrêté requires stating the contract languages | Not found; **Counsel** | Product decision: FR + AR recommended for the market |
| R-25 | Air passenger rights | No national regime found; Montreal Convention status unverified | **Unverified** | Fare-rule disclosures; check with counsel |
| R-26 | Payment card security (PCI DSS) | With hosted gateway pages, the merchant scope stays small (SAQ A-type); card data never touches our servers (non-negotiable 7) | Industry standard; confirm with gateway | The redirect/hosted model keeps scope low |

**Localization decisions** (details in the backlog, `L10N-*`):

| Topic | Recommended default |
|---|---|
| Languages | French (primary) and Arabic (RTL); English secondary |
| Currency | TND with 3 decimals |
| Time zone | Africa/Tunis display for customer instants; flight times stay in airport local time (already done) |
| Phone | +216 default with E.164 validation |
| Names | Latin transliteration hint (airlines require Latin names) |
| Identity documents | National identity card (CIN) and passport where suppliers require them |

**Recommended compliance work:**
- **Engineering:** consent capture, data-subject tooling, legal pages, and a processing inventory for the INPDP filing.
- **Client and counsel:** the INPDP filings, licence evidence and terms.

---

## 9. Functional and technical gap analysis

The full matrix of 90+ requirements is in the [backlog](ota-requirements-gap-backlog.md). This section summarises.

### 9.1 Architecture reviews raised by this assessment
Per CLAUDE.md, these are raised and **not changed silently**. Each needs a decision, then an ADR.

```
ARCHITECTURE REVIEW 1: payment provider for a Tunisian merchant
Current assumption: ADR 0006 (Accepted 2026-10-05): Stripe, manual capture, Payment Element; charge in USD/EUR/GBP (Q5).
Concern: Stripe does not support Tunisian accounts (stripe.com/global). Tunisian residents cannot practically pay foreign merchants (BCT caps). Tunisian gateways use hosted redirect pages, which our port has no entry mode for, and most lack documented pre-authorization or idempotency keys.
Recommendation: Supersede ADR 0006 for the Tunisian market: a Tunisian gateway (shortlist Flouci, which documents pre-authorization, capture, cancel, refund and signed webhooks; ClicToPay via the client's bank if SMT confirms two-phase support), a hosted-redirect PaymentEntryMode, the adapter persisting provider ids before redirect, and TND with 3 decimals end to end. Keep the Stripe adapter for a possible international entity later.
Reason: market fit, exchange control, and keeping card data off our servers.
Impact: new adapter + entry mode + customer return page (~10–16 dev-days likely); ADR 0010 minor-unit rule for TND; ADR 0005 changes only if no pre-authorization (see review 3).
Decision: pending client (gateway contract) and engineering ADR.
```

```
ARCHITECTURE REVIEW 2: Amadeus product and ticketing
Current assumption: ADR 0019: Amadeus first; the adapter maps Self-Service REST (Flight Offers Search and Price); R1 left Self-Service vs Enterprise open.
Concern: Self-Service is reported decommissioned (17 July 2026). Self-Service Flight Create Orders was never available to companies in Tunisia. Ticketing needs a consolidator or IATA accreditation. Order management works only by the Amadeus order id (no lookup by our reference).
Recommendation: Supersede ADR 0019's Self-Service assumption: Amadeus Enterprise via Amadeus Tunisie (Office ID) with an explicit ticketing party; a booking ADR that persists the PNR id before returning and writes our reference into the PNR if supported; add cancel and ticketing operations to the flight port.
Reason: the only realistic production path in Tunisia.
Impact: re-mapping plus booking, cancel and ticketing (25/45/80 dev-days); contract lead time on the critical path.
Decision: pending client (Amadeus contract, ticketing party) and engineering ADR.
```

```
ARCHITECTURE REVIEW 3: capture timing and fulfilment
Current assumption: ADR 0005/0021: capture on a confirmed booking (PNR).
Concern: a PNR is not a ticket; capture before issuance can charge a customer who receives no ticket. Without a gateway pre-authorization, authorize → book → capture is impossible.
Recommendation: add Ticketing/Fulfilled/FulfilmentFailed states with a deadline watch, and capture on ticket issue. If the gateway lacks pre-authorization: PNR on hold → charge → ticket, with cancel-on-failure.
Reason: customer and money safety.
Impact: 8/12/20 dev-days plus mock scenarios and tests.
Decision: engineering ADR once the ticketing party is known.
```

```
ARCHITECTURE REVIEW 4: hosting location and data transfer
Current assumption: Azure (ADR 0003, 0031), region undecided (Q2).
Concern: Law 2004-63 requires INPDP authorisation for every transfer abroad (silence = refusal) and has nationality conditions for processors.
Recommendation: decide hosting with counsel: either a Tunisian host or data centre (for example a Tunisian cloud or colocation) or Azure EU with an INPDP authorisation filed early. Keep the architecture cloud-neutral where cheap (containers, SQL Server).
Reason: legal feasibility on the critical path.
Impact: infrastructure-as-code choice and timeline; possibly the managed services assumed in ADR 0003/0031.
Decision: client + counsel, by week 4 of the plan.
```

### 9.2 Top gaps by severity (excluding the external integrations themselves)

| # | Gap | Severity | Likely effort (dev-days) |
|---|---|---|---|
| 1 | Ticketing / fulfilment lifecycle; capture after ticketing | P0 | 12 |
| 2 | Supplier cancellation port, CancellationPending, refund quote from fare rules or supplier | P0 | 15 |
| 3 | Hosting, infrastructure as code, deployment pipeline with migration scripts, environments | P0 | 12 |
| 4 | Real alerting, readiness checks, Worker heartbeat, telemetry required in Production | P0 | 10 |
| 5 | Outbox dead-letter replay; queue for "booking found after failure" (abandoned-pending handling is P1, PAY-07) | P0 | 6 |
| 6 | Email provider and FR/AR templates; e-ticket and itinerary document | P0 | 17 |
| 7 | Markup and service-fee engine with maker-checker configuration; price breakdown display | P0 | 11 |
| 8 | i18n framework, French and Arabic, RTL, Arabic font | P0 | 17 |
| 9 | Legal pages, consent capture, terms acceptance evidence, data-subject tooling | P0 | 13 |
| 10 | Persisted session keys, Key Vault wiring, Key Vault-wrapped document key, edge security headers | P0 | 9 |
| 11 | Financial reconciliation (gateway settlement vs captures and refunds) — basic export for the pilot | P0 (basic) / P1 (full) | 5 / 10 |
| 12 | Airport autocomplete, support/404 pages, localised forms (homepage basics P1) | P0 | 18 (+5) |
| 13 | Admin: filters, payments list, exports, fee configuration (P0); dashboard, audit view, customer lookup (P1) | P0/P1 | 25 |
| 14 | Fail-closed Production composition (P0); audit-log tamper resistance, staff emergency lock, vulnerability gate (P1) | P0/P1 | 6 |
| 15 | Backup and DR runbook and drill (P0); distributed rate limiting / WAF (P1) | P0/P1 | 6 |

### 9.3 Documentation drift found (to correct in the next code PR)
- `CLAUDE.md` still says "Phase 3 in progress" and "no accepted payment ADR (0006)"; `progress.md` says Phase 4 and ADR 0006 accepted.
- `docs/architecture/payment-lifecycle.md` says ADR 0006 is Proposed and that refunds are not built.
- `docs/architecture/booking-lifecycle.md` shows an outdated sequence, plus states that do not exist (Fulfilled, CancellationPending).
- `observability.md` marks existing runbooks as planned.
- `failure-scenarios.md` claims 45 rows but has 49. Its statuses are prose, F-62 and F-36 are under-claimed, and F-17, F-25 and F-10/15 are over-claimed at the E2E level.
- `docs/runbooks/staff-access.md:43` says tokens "stop working at once". Issued tokens and open sessions (up to 8 h) survive account disablement.
- `progress.md` row 20 puts hotels out of launch scope, yet rows 21–25 build hotels.

---

## 10. Production security and reliability requirements

### Verified strengths [Code][Test]
- **Deny by default:** every endpoint declares a policy, enforced by `EndpointAuthorizationTests.Every_endpoint_declares_authorization` in Development, Staging and Production.
- **Access control:**
  - permission-based staff policies, with no role-name checks;
  - MFA required on staff tokens and sessions;
  - permissions re-read on every request.
- **Ownership:** customer ownership (IDOR) tests across selections, orders, travellers, checkout and sessions.
- **CSRF and cookies:** CSRF headers on both BFFs; `__Host-` cookies; PKCE; return-URL restriction.
- **API transport:** CORS allow-list; API security headers; per-client rate limits; AllowedHosts.
- **Personal data:**
  - AES-256-GCM envelope encryption of travel documents, with audited access and crypto-shredding;
  - a retention purge job;
  - legal hold with maker-checker.
- **Payments:**
  - no card data on our servers; card-like numbers are refused in audit reasons;
  - webhook signature verification, dedupe and lookup (never trusting event content).
- **Supply chain:** SHA-pinned CI, gitleaks, CodeQL, Dependabot, oasdiff.

### Required before production (beyond section 9.2)

| Requirement | Today | Needed |
|---|---|---|
| Identity tenants | none | Entra External ID (customers) and Entra ID (staff) or alternatives; verify the MFA claim shape; federated sign-out; accept ADR 0008 |
| Secrets | user-secrets only; no Key Vault provider; document key is a raw configuration value | Key Vault (or equivalent) with managed identity; the document key wrapped by an HSM-backed key; rotation runbook |
| Session key ring | ephemeral per instance | persisted, shared, protected |
| Frontend headers | none on SSR/SPA | CSP (nonce), HSTS, frame-ancestors, nosniff; `allowedHosts` |
| Rate limiting | in memory per instance | edge WAF or distributed limiter; values decided (Q10) |
| Audit log | append-only by convention | DB permissions (INSERT/SELECT only) or ledger tables; export |
| Staff incident response | revocation needs a second admin; sessions live up to 8 h | single-person emergency lock (audited); runbook fix |
| Dependency risk | no vulnerability gate | `dotnet list package --vulnerable`, `npm audit`, SBOM |
| Supplier traffic logging | none yet | a redaction layer before any supplier request/response capture (non-negotiable 9) |
| Security testing | SAST only | DAST baseline, external penetration test, and the Tunisian audit (R-22) before launch |
| Availability targets | TBD | Client to set (suggested 99.9% customer API, RPO ≤ 5 min, RTO ≤ 4 h) |
| Backup / DR | none | point-in-time restore, long-term retention, restore drill, DR runbook; note crypto-shredding does not reach backups |
| Load | none | load test of search and checkout against the supplier's look-to-book limits |

---

## 11. Demo readiness

Details, the script and the setup checklist are in the [roadmap](ota-delivery-roadmap.md#1-client-demo). The demo date is **unknown** (not recorded in the repository).

| Capability | Classification |
|---|---|
| Customer sign-in (Development identity) | Ready with documented limitation (not the real tenant) |
| Flight search, results, filters, sort | Ready to demonstrate (mock fares in TND) |
| Price change / expired / sold-out | Ready (mock destinations ZPC, ZEX, ZSO) |
| Hotel search and selection | Ready with limitation (mock hotels, thin content) |
| Traveller entry, documents (ZDR) | Ready |
| Order and booking creation | Ready |
| Test payment (approve, decline, retry) | Ready (mock test methods; no real money) |
| Stripe card step | Not suitable (needs test keys, and not the Tunisian path) |
| Confirmation and My trips | Ready |
| Cancellation request | Ready |
| Admin sign-in, queues, order detail and timeline | Ready with limitation (Development staff identity; role through local configuration) |
| Refund approval (maker-checker) | Ready with limitation (a second staff session must be set up by hand) |
| Supplier timeout / pending reconciliation | Not suitable (mock bookings are per process) |
| Confirmation email | Not suitable (recording sender only); describe instead |
| French or Arabic | Not available |

**Message for the client:** a successful demo shows the product's shape and safety design. **It is not evidence of production readiness.**

---

## 12. MVP (pilot) and full-production readiness

### 12.1 Recommended pilot scope (controlled launch)
**In scope:**
- Flights: one-way and return, all cabins, 1–9 passengers.
- Tunisian residents; TND card payments through one Tunisian gateway.
- Amadeus Enterprise (or a consolidator) with ticketing.
- Customer journey in French, Arabic and English, with legal pages, e-ticket email and My trips.
- Cancellation through staff with a quote; refunds through maker-checker.
- Admin essentials: queues, search and filters, payments list, exports, fee configuration.
- Hosted with monitoring, alerts and backups.
- A limited audience: invite-only or a capped volume, for example 20–50 bookings a week.

**Out of pilot scope:**
- hotels (phase 2);
- multi-city;
- changes and exchanges (handled by support at the airline or consolidator desk);
- promotions;
- saved travellers;
- B2B.

### 12.2 Readiness gates

| Gate | Mandatory criteria | Evidence | Accountable | Known blockers |
|---|---|---|---|---|
| **1. Internal development** | Build green; all tests pass; architecture tests; contract snapshots | CI run | Engineering | — (met today) |
| **2. Client demo** | Scripted journeys work on a clean local database; known limitations listed; no real payments or data | Rehearsal run, checklist | Engineering | Second staff session; email cannot be shown |
| **3. End-to-end sandbox** | Real Amadeus test environment and gateway sandbox; search → book → ticket (test) → capture → cancel → refund; reconciliation jobs verified across Api and Worker; Staging hosted | Contract suites against sandboxes (`ProviderContracts`), Staging E2E | Engineering | Amadeus Enterprise access, gateway sandbox keys, hosting |
| **4. UAT** | All P0 backlog items done; FR/AR content reviewed; legal pages approved by counsel; staff trained on runbooks; UAT scripts passed with no open Critical/High defects | UAT sign-off sheet | Client + engineering | Counsel, translations |
| **5. Limited pilot** | Production environment, real credentials in a vault; INPDP declaration/authorisations filed and granted; agency licence and ministry notification; gateway live; alerting on-call; backups tested; penetration test with Critical/High fixed; financial reconciliation (daily export) | Go-live checklist signed by client | Client (business owner) | INPDP, contracts, audit |
| **6. Production launch** | Pilot KPIs met for 4+ weeks (booking success, zero unreconciled money, refund SLA); P1 backlog done (excluding phase-2 hotel items HTL-* and CUS-08); DR drill passed; capacity tested; support rota | Pilot report | Client + engineering | — |
| **7. Post-launch operations** | Monthly access reviews; quarterly restore drill; annual security audit (R-22); dependency updates; incident reviews | Operations log | Client operations | Staffing |

### 12.3 Quality standard and defect policy
**We do not promise a bug-free application.** We define a measurable standard instead.

**Severity and fix targets during the pilot:**

| Severity | Definition | Fix target |
|---|---|---|
| Critical | Wrong charge, lost booking, data leak, security bypass | Stop sales; fix and post-mortem within 24 h |
| High | A journey is blocked for some customers; a reconciliation mismatch | Fix within 3 working days |
| Medium | Degraded UX with a workaround | Next release |
| Low | Cosmetic | Backlog |

**Release criteria:**
- CI green: build, all unit, integration, contract and E2E tests, axe;
- no open Critical or High defects;
- failure-scenario catalog rows touched by the change are tested;
- a reviewer agent or production review for money, booking or security changes;
- the client approves production releases (Q4).

**Regression:** full backend suite and E2E on every PR (already in CI), plus a Staging smoke journey after each deploy.

**Limits of evidence:** passing tests prove behaviour against mocks and sandboxes, not against live airline and bank behaviour. That is why the pilot is capped and monitored.

---

## 13. Delivery estimates and timelines

### 13.1 Capacity and estimating assumptions
1. **Team:** one developer working with Claude Code (the current mode), at 4 productive developer-days per week. That leaves 20% for reviews, support, meetings, client calls and environment issues.
2. **Units:** effort is given in **conventional developer-days** (what an experienced engineer would need unaided), low / likely / high, from the audits.
3. **Observed velocity:** the repository's history shows AI-assisted delivery of greenfield, well-specified code far faster than conventional estimates. Thirty-four progress rows were delivered between 2026-09-24 and 2026-10-10. Those rows mix documentation, foundation and feature work, so the inference is rough.
   - The forecast therefore **compresses code-heavy, well-specified work by about 2.5×** (from the likely column).
   - It compresses supplier and payment integration by only 1.5×, because it depends on external behaviour, sandboxes and certification.
   - It does **not** compress UAT, defect fixing, certification, waiting or operations work.
   - This factor is an assumption and a risk: if it does not hold, use the conventional figures, which roughly double the engineering part.
4. **External lead times (forecast):**

   | Item | Lead time |
   |---|---|
   | Amadeus Enterprise contract and credentials, plus ticketing arrangement | 8–16 weeks (Unverified; depends on Amadeus Tunisie and accreditation status) |
   | Gateway merchant onboarding | 3–8 weeks (Flouci states 4–10 business days for card activation after KYB) |
   | INPDP authorisation | 1–3 months (legal deadline 1 month; silence = refusal, so plan to follow up) |
   | Counsel review of terms and policies | 3–6 weeks |
   | Translations | 2–4 weeks |
   | Penetration test | 2–4 weeks, plus fixes |

5. **Client decisions:** answered by the dates in section 15. Each late answer on the critical path delays the plan by the same amount.

### 13.2 Effort by workstream (conventional developer-days)

| # | Workstream | Low | Likely | High | Critical path? | External blockers |
|---|---|---|---|---|---|---|
| W0 | Demo preparation | 2 | 3 | 5 | for demo only | — |
| W1 | Booking and financial correctness (ticketing, cancel port, dead letters, booked-after-release, abandoned pending, fail-closed composition, basic reconciliation export) | 28 | 42 | 69 | yes | ticketing party |
| W2 | Flight supplier: Amadeus Enterprise (re-map, book, retrieve, cancel, ticketing, sandbox verification) | 25 | 45 | 80 | **yes** | Amadeus contract, Office ID, IATA/consolidator |
| W3 | Tunisian payment gateway (redirect entry mode, adapter, TND 3 decimals, return page) | 10 | 16 | 25 | **yes** | merchant contract |
| W4 | Platform, hosting and security (hosting/IaC/CD, Key Vault, key ring, tenants, headers, rate limiting, readiness and alerts, backup/DR, audit hardening, email provider, vulnerability gate, emergency lock) | 33 | 55 | 89 | yes | hosting decision, tenants |
| W5 | Customer product for the pilot (legal pages, price breakdown and fee model, autocomplete and homepage, e-ticket/itinerary, support/404, localised forms, refund status, basic account) | 32 | 52 | 82 | partly | fee policy |
| W6 | Localization: i18n, French, Arabic, RTL | 11 | 17 | 26 | partly | translations |
| W7 | Admin essentials for the pilot (filters, payments list, audit view, exports, fee configuration with maker-checker, light dashboard, customer lookup) | 15 | 25 | 40 | no | KPI definitions |
| W8 | Compliance engineering (consent evidence, data-subject tooling, processing inventory, children's-data handling per counsel, audit preparation) | 8 | 13 | 20 | partly | counsel |
| W9 | Testing, load, penetration-test fixes, UAT defect resolution | 20 | 31 | 52 | yes | UAT availability |
| W10 | Runbooks, release process, operations readiness, staff training material | 5 | 8 | 13 | no | — |
| | **Pilot total (W1–W10)** | **187** | **304** | **496** | | |
| W11 | Phase 2 hotels (Hotelbeds or similar: adapter, content, cancel, certification, hotel UX) | 23 | 37 | 58 | after pilot | hotel contract and certification |
| W12 | Full back-office (reports, KPIs, promotions, supplier health, full reconciliation incl. supplier statements) | 17 | 30 | 45 | after pilot | — |
| W13 | Benchmark features (multi-city, fare calendar, saved travellers, richer results, changes and exchanges) | 15 | 28 | 45 | after pilot | supplier capabilities |
| | **Full production additional (W11–W13)** | **55** | **95** | **148** | | |

### 13.3 Calendar forecast (from 2026-10-12)
**Pilot, likely case.**

| Part | Conventional likely | Compression | Effective |
|---|---|---|---|
| Code-heavy (W1, W4–W8, W10) | 212 dev-days | ÷ 2.5 | ≈ 85 dev-days |
| Integrations (W2, W3) | 61 | ÷ 1.5 | ≈ 41 |
| Testing and UAT (W9) | 31 | ÷ 1 | 31 |
| **Total** | | | **≈ 157 effective dev-days ≈ 39 weeks of engineering at 4 dev-days/week** |

Engineering therefore ends around week 40 (after the week-1 demo), so the likely go-live is weeks 40–42. External lead times run in parallel with engineering and are not on the critical path if started in weeks 1–2. Waiting time is not added on top, but integration sandbox work cannot start before credentials arrive (forecast week 10–16).

| View | Low | Likely | High |
|---|---|---|---|
| A. Client demo | now | 1 week | 2 weeks |
| B. Pilot go-live | ~26 weeks (mid-Apr 2027) | **~40–42 weeks (Jul–Aug 2027)** | ~52+ weeks (Oct 2027+) |
| C. Full production | pilot + 10 weeks | **pilot + ~14 weeks (Oct–Nov 2027)** | pilot + 24 weeks (2028) |

**Confidence:**

| View | Confidence | Main uncertainties |
|---|---|---|
| Demo | **High** | — |
| Pilot | **Low–medium** | dominated by Amadeus Enterprise access, INPDP and the hosting decision |
| Full production | **Low** | — |

Week-by-week plan: [roadmap](ota-delivery-roadmap.md#4-week-by-week-forecast).

**Capacity lever:** a second developer from week 4 would let platform/infrastructure and customer-product work run in parallel with integrations. That would likely bring the pilot forward by 6–10 weeks, but not past the external critical path. It is stated only as a lever, since the plan assumes one developer.

---

## 14. Critical path and risks

```mermaid
flowchart LR
  D1[Decide entity, licence,<br/>gateway, hosting<br/>wk 1-4] --> C1[Amadeus Enterprise contract<br/>+ ticketing party<br/>wk 1-16]
  D1 --> C2[Gateway merchant onboarding<br/>sandbox keys wk 7-9]
  D1 --> C3[INPDP declaration +<br/>transfer authorisation<br/>filed wk 7, decided by wk 34]
  D1 --> H[Hosting decided wk 4<br/>Staging wk 10-12]
  C1 --> I1[Amadeus sandbox integration<br/>+ ticketing wk 16-22]
  C2 --> I2[Gateway integration wk 13-15]
  H --> SB[Gate 3: end-to-end sandbox<br/>wk 23-25]
  I1 --> SB
  I2 --> SB
  SB --> U[Product completion wk 26-30<br/>hardening + UAT wk 31-36]
  C3 --> P
  U --> P[Gate 5: pilot<br/>wk ~40-42]
```

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| Amadeus Enterprise access slow or unaffordable for a new agency | High | Delays the pilot by months | Start now. Parallel inquiry with a consolidator offering an API, or another GDS/NDC aggregator (Sabre, Travelport, Duffel adapters exist as scaffolds or mappings) |
| No Tunisian gateway supports pre-authorization reliably | Medium | Lifecycle change (review 3) | Sandbox-test Flouci early; design the PNR-hold flow as the fallback |
| INPDP refuses or delays transfer authorisation | Medium | Hosting must move to Tunisia | Decide hosting with counsel by week 4; containerise for portability |
| Withdrawal right (R-12) applies to non-refundable fares | Medium | Refund liability | Counsel opinion before the fare policy and terms are written |
| Single developer unavailable | Medium | Full stop | Documentation discipline (already strong); runbooks; consider a second engineer |
| AI-assisted velocity lower than assumed | Medium | Engineering +60–100% | Track burn-up from week 4 and re-forecast monthly |
| Supplier look-to-book limits or costs | Medium | Search costs | Caching, rate limits, edge protection (W4) |
| Exchange control blocks paying foreign suppliers | Medium | Settlement model | Counsel and bank early (R-17) |

---

## 15. Pending client decisions and external dependencies

The full register, with owners, deadlines and blocked work, is in the [roadmap](ota-delivery-roadmap.md#6-decision-and-dependency-register). It extends `docs/requirements/open-questions.md` Q1–Q16.

### Must be answered first
**By week 2:**
- Legal entity and agency licence category (A/B), and IATA status.
- Gateway choice and contract start.
- Amadeus contract route and ticketing party.
- Pilot scope (flights only, recommended).

**By week 4:**
- Hosting location, with counsel.
- Languages.

**By week 6:** fee and markup model.

### Engineers can decide
These are recorded as revisitable defaults:
- the technical design of the redirect payment mode;
- the ticketing states;
- alerting thresholds as starting values;
- the i18n framework;
- the infrastructure-as-code tooling (once hosting is known);
- the admin features' order.

### Professionals must decide
- **Tunisian counsel:** INPDP filings, the withdrawal right, children's data, processor nationality, agency rules, the security-audit classification, language obligations.
- **Tax adviser:** e-invoicing, VAT on fees, stamp duty.
- **Partner bank:** foreign-currency supplier settlement.

---

## 16. Prioritized implementation roadmap

Each phase is detailed in the roadmap; each item maps to backlog IDs.

| Phase | Weeks (likely) | Content |
|---|---|---|
| 0. Demo | 1 | Rehearse, seed, small fixes (W0) |
| 1. Foundations without external dependencies | 2–9 | ADRs for reviews 1–4; W1 correctness (ticketing states, dead letters, booked-after-release, fail-closed); fee engine and price breakdown; W6 i18n framework; headers, readiness and alerting code, vulnerability gate; processing inventory |
| 2. Hosting and Staging | 7–12 | IaC, CD with migration scripts, vault, key ring, tenants, email provider, Staging with mocks |
| 3. Integrations | 13–25 | Gateway adapter and redirect mode (weeks 13–15); Amadeus Enterprise mapping, booking, ticketing, cancel (weeks 16–22); end-to-end sandbox, Gate 3 (weeks 23–25) |
| 4. Product completion | 26–30 | Autocomplete, e-ticket, refund status, legal pages, consent and data-subject tooling, admin essentials, Arabic/RTL, translations |
| 5. Hardening and UAT | 31–36 | Load test, penetration test and fixes, UAT, runbooks, staff training; Gate 4 |
| 6. Pilot | 37–42 → | Production environment, go-live checklist, Gate 5 (~40–42); capped volume; daily reconciliation |
| 7. Phase 2 | after pilot | Hotels, full back-office, benchmark features |

---

## 17. Objective launch acceptance criteria (pilot)

1. 50 consecutive Staging sandbox bookings across scenarios complete with **zero unreconciled money**: every capture has a ticket, and every failure is voided or refunded.
2. The failure-scenario catalog has every P0 scenario covered at the listed level, including ticketing failure, booking found after failure, outbox replay, gateway unknown and refund failure.
3. The penetration test has no open Critical or High findings. The Tunisian security audit has been performed (R-22).
4. A restore drill restores to a point in time within the agreed RPO and RTO.
5. Alerts fire in Staging for each defined condition and reach the on-call person.
6. Legal pages, terms, privacy notice and withdrawal disclosures are approved in writing by counsel. INPDP filings are accepted. The agency licence and ministry notification are evidenced.
7. Customer journeys pass axe WCAG 2.2 AA in FR, AR (RTL) and EN at 360, 768 and 1440px.
8. The gateway and supplier contract suites pass against their sandboxes, and adapters are promoted to ProductionReady only with that evidence.
9. Staff complete the runbook exercises: pending confirmation, capture failed, refund failed, booked-after-release, outbox replay.
10. The client signs the go-live checklist.

---

## 18. Evidence and source references

### Repository evidence (key files)
**Hosts:**
- `src/backend/Hosts/Api/Program.cs` (environment gates, lines 159–178; provider composition 74–101)
- `src/backend/Hosts/Worker/WorkerComposition.cs` (recording email sender, mocks)

**Orders:**
- `src/backend/Modules/Orders/Modules.Orders/Domain/Order.cs` (item states, ticketing field, settlement)
- `.../Application/AuthorizeCheckoutHandler.cs`
- `.../Application/BookingOrchestrator.cs` (reconciliation windows; `BookingFoundAfterFailure` 314–318)

**Payments:**
- `.../Application/PaymentAttemptReconciliation.cs`
- `.../Application/Refunds.cs`
- `.../Application/PaymentProviderComposition.cs` (no zero-provider check)

**Infrastructure and integrations:**
- `src/backend/BuildingBlocks/Background/Persistence/BackgroundProcessing.cs` (`MaxAttempts = 10`)
- `src/backend/Integrations/Flights/Integrations.Flights.Amadeus/AmadeusFlightProvider.cs` (booking NotImplemented)
- `src/backend/Integrations/Payments/Integrations.Payments.Stripe/StripePaymentProvider.cs` (`IsProductionReady => false`)

**Frontend:**
- `src/frontend/projects/customer-web/src/app/app.routes.ts`, `booking/stripe.ts` (`minorUnits`), `server.ts` (no security headers)
- `src/frontend/projects/admin-web/src/app/app.routes.ts`

**Tests:**
- `tests/backend/Api.IntegrationTests/EndpointAuthorizationTests.cs`, `CheckoutBookingTests.cs`, `AdminOperationsEndpointTests.cs`, `CustomerSessionTests.cs`, `AccessRoleGrantTests.cs`
- `tests/backend/ProviderContracts/*`
- `tests/e2e/specs/**`

**CI:** `.github/workflows/ci.yml`, `codeql.yml`, `.github/dependabot.yml`

**Docs:** `docs/progress.md` rows 1–34; ADRs 0005, 0006, 0008, 0019–0033; `docs/requirements/open-questions.md`

### Test evidence observed in this assessment
- **CI** (`gh run list`, 2026-10-10): CI and CodeQL green on `main` (17:30Z) and on `feat/design-meta-lists-main` (18:14Z).
- **Local run** (2026-10-10): customer-web 86/86, admin-web 42/42 unit tests; Playwright 16 passed and 11 skipped (database journeys need `E2E_FLIGHTS_DB`).
- **Backend:** test method counts (835) come from source inspection, not from a run in this assessment. CI runs the full suite on every PR.

### External sources (accessed 2026-10-10/11)

**Personal data and Council of Europe**

| # | Source | Date / type |
|---|---|---|
| S1 | [Loi organique n° 2004-63 du 27 juillet 2004 (consolidated)](https://legislation-securite.tn/wp-content/uploads/sites/5/2023/11/Loi-n°-2004-63-du-27-Juillet-2004-Fr.pdf) | 2004; consolidated copy |
| S2 | [Décret n° 2007-3004 du 27 novembre 2007](https://legislation-securite.tn/wp-content/uploads/sites/5/2023/11/Decret-n°-2007-3004-du-27-Novembre-2007-Fr.pdf) | 2007 |
| S3 | [BKA practical guide on Tunisian data protection](https://bkassocies.tn/en/practical-guide-application-of-tunisian-legislation-on-personal-data-protection/) | Apr 2024; secondary |
| S4 | [Tunisia moves to replace its data law](https://globallawexperts.com/tunisia-moves-replace-its-twentyyearold-data/) | 2025–26; secondary |
| S5 | [AllAfrica: data protection bill in Parliament](https://fr.allafrica.com/stories/202507210438.html) | Jul 2025; press |
| S6 | [Council of Europe: Tunisia party to Convention 108](https://www.coe.int/en/web/data-protection/home/-/asset_publisher/RMbj8Pk1ApgJ/content/welcome-tunisia-new-party-to-convention-108) | 2017; official |

**E-commerce and travel agencies**

| # | Source | Date / type |
|---|---|---|
| S7 | [Law 2000-83, unofficial translation](https://ictpolicyafrica.org/en/document/94x41x6wcz6?page=5) | unofficial |
| S8 | [Arrêté of 9 Aug 2007 on online travel agencies (reproduction)](https://www.webmanagercenter.com/2007/08/30/32456/les-regles-applicables-a-l-exercice-d-activite-d-agences-de-voyages-par-internet/) | Aug 2007 |
| S9 | [Category A cahier des charges (Ministry of Tourism)](https://www.tourisme.gov.tn/wp-content/uploads/2024/12/6.2.CahierchargesAFr.pdf) | 2006; official |
| S10 | [Décret 2006-2215](https://www.tourisme.gov.tn/wp-content/uploads/2025/04/D-2006_2215.pdf) | 2006; official |
| S11 | [IATA: Tunisia accreditation requirements](https://www.iata.org/en/services/travel-agency-program/accreditation-travel/country-requirements/a52w0000000fxp5aaa/pax/) | official |
| S12 | [IATA NewGen ISS in Tunisia](https://africanmanager.com/les-agences-de-voyages-en-tunisie-adhereront-a-partir-du-1er-juin-2023-au-modele-daccreditation-nouvelle-generation-de-liata/) | 2023; press |

**Payments and exchange control**

| # | Source | Date / type |
|---|---|---|
| S13 | [BCT Circular 2019-02](https://www.mtc.gov.tn/fileadmin/StartupAct/Cir_2019_02_fr.pdf) | 2019 |
| S14 | [Carte Technologique Internationale (idaraty.tn)](https://idaraty.tn/fr/procedures/obtenir-la-carte-technologique-internationale-la-poste-personne-physique) | official portal |
| S15 | [Exchange code under review](https://fr.allafrica.com/stories/202606050261.html) | Jun 2026; press |
| S16 | [BCT Circular 2026-10 on payment institutions](https://managers.tn/2026/09/26/nouvelle-circulaire-de-la-bct-voici-ce-qui-change-pour-les-etablissements-de-paiement/) | Sep 2026; press |
| S17 | [BCT payment facilitator guidelines](https://www.leconomistemaghrebin.com/2024/01/12/bct-publication-des-lignes-directrices-pour-exercice-de-activite-de-facilitateur-de-paiement-a-ne-pas-publier/) | Jan 2024; press |

**Tax and cybersecurity**

| # | Source | Date / type |
|---|---|---|
| S18 | [KPMG Tunisia tax circular, e-invoicing](https://assets.kpmg.com/content/dam/kpmgsites/tn/pdf/circulaires-fiscales/Circulaire%20fiscale%20f%C3%A9vrier%202026%20final.pdf.coredownload.inline.pdf) | Feb 2026; secondary |
| S19 | [PwC Tunisia, other taxes](https://taxsummaries.pwc.com/Tunisia/Corporate/Other-taxes) | secondary |
| S20 | [Mandatory IT audit fines (decree-law 2023-17)](https://managers.tn/2023/03/13/une-amende-allant-jusqua-100-mille-dinars-pour-les-entreprises-tunisiennes-qui-nauditent-pas-leur-systeme-dinformation/) | Mar 2023; press |
| S21 | [Cybersecurity implementing arrêtés](https://managers.tn/2023/09/15/jort-de-nouvelles-mesures-pour-renforcer-la-cybersecurite) | Sep 2023; press |

**Amadeus**

| # | Source | Date / type |
|---|---|---|
| S22 | [amadeus4dev: Moving to production (Tunisia excluded from Flight Create Orders)](https://raw.githubusercontent.com/amadeus4dev/developer-guides/master/docs/API-Keys/moving-to-production.md) | official guide |
| S23 | [amadeus4dev: Flights guide](https://raw.githubusercontent.com/amadeus4dev/developer-guides/master/docs/resources/flights.md) | official guide |
| S24 | [PhocusWire: Amadeus to shut down Self-Service portal](https://www.phocuswire.com/amadeus-shut-down-self-service-apis-portal-developers) | Feb 2026; press (summary only, page blocked) |
| S25 | [GitHub issue quoting the portal decommission notice](https://github.com/abhinavmathur-atlan/mcp-travel-assistant/issues/4) | Sep 2026; secondary. **Confirm with Amadeus** |

**Hotel supply**

| # | Source | Date / type |
|---|---|---|
| S26 | [Hotelbeds booking API workflow](https://developer.hotelbeds.com/documentation/hotels/booking-api/workflow/) | official |
| S27 | [Hotelbeds certification](https://developer.hotelbeds.com/documentation/hotels/knowledge-base/) | official |

**Payment gateways**

| # | Source | Date / type |
|---|---|---|
| S28 | [Flouci API docs](https://docs.flouci.com/llms.txt): pre-authorization, confirm, cancel, refund, webhooks | official, changelog Oct 2026 |
| S29 | [Konnect API docs](https://docs.konnect.network/docs/en/api-integration/endpoints/initiate-payment) | official |
| S30 | [machour/clictopay SDK](https://github.com/machour/clictopay) | **unofficial**; SMT's official specification is needed |
| S31 | [Stripe global availability](https://stripe.com/global) | official |

---

## 19. Open questions and confidence limitations

- **No backend tests were run in this assessment.** Backend test counts and "test exists" claims come from source inspection; CI ran the suite green on 2026-10-10.
- **Production behaviour cannot be verified,** because nothing is deployed. Security headers at the edge, identity tenants, scale-out, backups and email are unverified by definition.
- **Amadeus:** the Self-Service shutdown rests on secondary sources that quote Amadeus, and developers.amadeus.com could not be loaded. Enterprise API shape, sandbox, costs and idempotency are unknown until contract talks.
- **Gateways:** ClicToPay has no public official documentation. Flouci's hold lifetime and partial refunds are unconfirmed. Konnect has no documented pre-authorization.
- **Legal:** consolidated and unofficial texts were used. Whether the 2007 arrêté is still in force, VAT on fees, stamp duty, the Montreal Convention status, cookie rules and the status of the new data and exchange bills are all unconfirmed. **Nothing in section 8 is legal advice.**
- **Estimates** are forecasts with stated assumptions (section 13.1). The AI-assisted compression factor is the largest single estimating risk. Re-forecast monthly against actual progress.
- **Demo date, team availability beyond one developer, and the client's licence and IATA status are unknown.**
