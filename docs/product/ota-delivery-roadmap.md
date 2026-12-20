# OTA delivery roadmap and client demo

**Version 1 (2026-10-11). A forecast, not a commitment.**

This document is the plan view of the [production readiness assessment](ota-production-readiness-assessment.md). Requirement IDs (for example `PAY-01`) refer to the [gap backlog](ota-requirements-gap-backlog.md). Estimates assume one developer working with Claude Code; the assumptions are in assessment §13.1.

---

## 1. Client demo

**Demo date: unknown** (not recorded in the repository). Recommended relative schedule:

| When | What |
|---|---|
| D-5 working days | Freeze the demo branch |
| D-3 | Full rehearsal on a clean database |
| D-1 | Final rehearsal and fallback check |
| D-day | Demo |

**Principles:**
- Mock suppliers and the mock payment provider only.
- No real cards, no real personal data, no production systems.
- Present it as **"the product's shape and safety design on simulated suppliers"**, never as production readiness.

### 1.1 What can be shown

| Capability | Classification | Notes |
|---|---|---|
| Customer sign-in | Ready with documented limitation | Development identity (one fixed test customer), not the real tenant |
| Flight search, results, sort, filters | Ready to demonstrate | Mock fares in TND, British-English dates (interim, Q2) |
| Price changed / offer expired / sold out | Ready | Destinations `ZPC`, `ZEX`, `ZSO` |
| Documents required | Ready | Destination `ZDR` |
| Hotel search, offer, price check, booking | Ready with limitation | Mock hotels; thin content; one room |
| Traveller entry and validation | Ready | Latin-letter names |
| Order creation and test payment (approve, decline, retry) | Ready | Mock test methods on the payment step |
| Booking confirmed, reference, My trips | Ready | |
| Cancellation request (customer) | Ready | Request only: staff complete it |
| Admin sign-in, queues, search, order detail and timeline | Ready with limitation | Development staff identity; role set through local configuration |
| Open refund case → approve (maker-checker) → refund executed | Ready with limitation | Needs a second staff session (see setup) and the Worker running |
| Staff access maker-checker | Ready with limitation | Same second-session requirement |
| Supplier timeout → pending → reconciled | Not suitable yet | Mock bookings live in one process; the Worker cannot see them |
| Stripe card form | Not suitable | Needs Stripe test keys, and is not the Tunisian path |
| Confirmation email | Not suitable | Recording sender only; describe it or show the timeline entry |
| French / Arabic | Not available | Say it is planned (`L10N-*`) |

### 1.2 Recommended demo sequence (about 25 minutes)
1. **Context (2 min):**
   - simulated suppliers and payments;
   - what is real: the order, payment and refund logic, the database, the security model;
   - what comes next: Amadeus, the Tunisian gateway, hosting.
2. **Search (4 min):**
   - TUN → CDG return, 2 adults, economy;
   - sort and filters;
   - mobile view (resize the browser to about 390px).
3. **Price safety (3 min):**
   - search TUN → `ZPC`, select, and show the explicit price-change acceptance;
   - optionally show `ZSO` sold out.
4. **Book a flight (6 min):**
   - sign in, enter travellers, pay with the *declined* test method;
   - retry with the *approved* method;
   - show the confirmed reference and My trips.
5. **Hotel (3 min):** a hotel search, the price check, and the booking with cancellation terms shown in the hotel's time zone.
6. **Customer cancellation request (1 min).**
7. **Operations (6 min):**
   - admin sign-in;
   - queues;
   - search by booking reference;
   - order timeline (append-only, actor, reason);
   - open a refund case as Operations;
   - approve it as Finance in the second browser: the Operations user cannot approve their own;
   - refund state updates once the Worker runs.
8. **Close (1 min):** the roadmap slide (milestones A, B and C from assessment §1).

### 1.3 Setup checklist
All commands are from `CLAUDE.md`.

**Prerequisites:**
1. Local SQL Server. On the current developer machine (a local note, not repository setup), `wsl docker start tb-e2e-sql` starts the existing E2E container.
2. Migrations applied for Flights, Orders, Access, Payments, Customers, Hotels, Notifications and `Integrations.Payments.Mock` (`dotnet ef database update ... --connection "<local>"`, local databases only).
3. Connection strings for the Api and the Worker set through user-secrets. Never commit them.
4. A document encryption key for local use, set through user-secrets (`Customers:DocumentEncryption`). It is needed for the `ZDR` scenario.

**Api:**
- Run in Development with:
  - `Authentication__CustomerSession__DevelopmentSignIn=true`
  - `Authentication__StaffSession__DevelopmentSignIn=true`
- Staff roles:
  - `Access__RoleAssignments__0__ObjectId=0c0de000-0000-4000-8000-0000000000a1` with `...__Roles__0=Operations`;
  - a **second** synthetic staff member, for example `Access__RoleAssignments__1__ObjectId=0c0de000-0000-4000-8000-0000000000b2` with `...__Roles__0=Finance`.

**Worker:** `dotnet run --project src/backend/Hosts/Worker`, with the same connection strings. It performs capture, void and refunds.

**Frontends:** `npx ng serve customer-web` and `npx ng serve admin-web` (dev server builds, which enable the Sign in stand-ins). Restart them after pulling new `design-system/` files.

**Second staff session:**
- Open a second browser profile at the admin-web dev URL.
- Sign in as the Finance member with `POST /api/admin/v1/session/development-sign-in`, body `{ "objectId": "0c0de000-0000-4000-8000-0000000000b2" }` and header `X-TB-Staff-Csrf: 1`.
- See `docs/runbooks/staff-access.md`.

**Rehearse:**
- Run the full sequence twice on a fresh database.
- Keep one already-booked order as a fallback.
- Optionally run `npx playwright test` in `tests/e2e` as a smoke test (database journeys need `E2E_FLIGHTS_DB`).

**Fallbacks:**
- If the live run fails, use the pre-booked order and a recorded screen capture of the same journey.
- If the Worker is not running, show the refund case approved and explain the asynchronous step.

### 1.4 Small fixes worth doing before the demo (optional, `W0`, about 2–3 days)

| Fix | Backlog ID | Effort | Value |
|---|---|---|---|
| Render the price breakdown | `CUS-06` | ~1 day | High: every benchmark shows it |
| Add a simple footer with placeholder legal links ("coming soon") | — | Hours | Avoids an obvious gap |
| Branded 404 page | `CUS-24` | Hours | — |
| A script that seeds the two staff roles and a pre-booked order | — | ~1 day | Repeatable setup |

---

## 2. M1 tasks (weeks 2–9, no external dependencies)
Ordered by value and risk. Each is a normal PR with tests.
1. ADRs for architecture reviews 1–4: Tunisian gateway, Amadeus Enterprise, capture after ticketing, hosting and data transfer. Decision inputs come from the client (§6).
2. Money-safety fixes:
   - `ADM-18`: booking found after release;
   - `ADM-17`: outbox replay;
   - `PAY-05`: fail-closed composition;
   - `PAY-04`: TND minor units;
   - `QA-03`: normalise the failure catalog.
3. Ticketing states and the deadline watch, with mock scenarios (`FLT-03`).
4. Fee and markup engine with maker-checker, plus the price breakdown (`BIZ-03`, `CUS-06`).
5. i18n framework and locale-driven formatting (`L10N-01`, `L10N-04`).
6. Security headers, readiness checks, Worker heartbeat, vulnerability gate, documentation drift (`PLT-06`, `PLT-08`, `PLT-11`, `PLT-15`).
7. Processing inventory and data-flow map for the INPDP filing (`CMP-01`).

## 3. Milestones and gates

| Milestone | Content (backlog) | Gate | Likely weeks from 2026-10-12 |
|---|---|---|---|
| Demo | §1 | Gate 2 | 1 |
| M1: foundations | M1 tasks above | Gate 1 kept green | 2–9 |
| M2: hosting and Staging | `PLT-01..05`, `07`, `09`, `10`, `14`; `AUTH-01/02/06/07/09`; `NTF-01` | Staging live with mocks | 7–12 |
| M3: integrations | `PAY-01..03`, `06`; `FLT-01..05`, `07`; `ADM-16`; `QA-06` | **Gate 3: end-to-end sandbox** | 13–25 (starts when credentials arrive) |
| M4: product completion and UAT | Customer, admin, localization, compliance, load, penetration test, UAT (see backlog order) | **Gate 4: UAT** | 26–36 |
| Pilot | Legal, contracts, operations readiness | **Gate 5: limited pilot** | ~40–42 |
| Production | Pilot KPIs over 4+ weeks; P1 items | **Gate 6** | pilot + ~14 |
| Phase 2 | Hotels, full back-office, benchmark features | — | after production |

The gate criteria are in assessment §12.2. Launch acceptance criteria are in §17.

## 4. Week-by-week forecast
Likely case. Planning start Monday 2026-10-12. One developer at about 4 productive days a week. Engineering (≈157 effective developer-days, assessment §13.3) ends around week 40, so go-live is likely in weeks 40–42.

**External tracks** (client-driven, in parallel):
- **E1:** Amadeus Enterprise contract and ticketing party.
- **E2:** gateway merchant onboarding.
- **E3:** counsel, INPDP filings and licence evidence.
- **E4:** translations.
- **E5:** penetration-test vendor and the Tunisian security audit.

| Weeks | Engineering (one developer) | External tracks | Exit check |
|---|---|---|---|
| 1 | Demo preparation and rehearsal; record decisions | Client starts E1 and E2; picks counsel (E3) | Demo done |
| 2–3 | ADRs (reviews 1–4); money-safety fixes; failure catalog | E1/E2 talks; decisions in §6 by week 2 | ADRs accepted |
| 4–6 | Ticketing states (mock); fee engine + breakdown; i18n framework | Hosting decided with counsel (week 4) | Ticketing failure tests green |
| 7–9 | Headers, readiness, alerting code; processing inventory; IaC start | INPDP declaration and transfer filing (E3); gateway sandbox keys expected | Filing submitted |
| 10–12 | Staging (IaC, CD, vault, key ring, tenants, email provider) | Amadeus credentials expected (weeks 10–16); translations ordered (E4) | Staging live with mocks |
| 13–15 | Gateway adapter + redirect mode, against the sandbox | — | Gateway contract suite green |
| 16–22 | Amadeus Enterprise: re-map, book, retrieve, ticketing, cancel; supplier redaction | Ticketing party test set-up | Sandbox booking and ticket test |
| 23–25 | End-to-end sandbox in Staging; reconciliation across hosts | — | **Gate 3** |
| 26–30 | Autocomplete, e-ticket and itinerary, refund status, legal pages, consent and data-subject tooling, admin essentials, Arabic/RTL | Counsel approves terms; translations delivered | Feature complete |
| 31–36 | Load test; penetration-test fixes; runbooks; UAT with client staff; defect fixing | Penetration test and audit (E5); INPDP decision | **Gate 4** |
| 37–42 | Production environment; go-live checklist; staff training; capped pilot start | Licence and ministry notification; gateway live; Amadeus production | **Gate 5: pilot** (~40–42) |
| 43–56 | Pilot support; P1 items (account, filters, reconciliation, audit viewer, dashboards) | Hotel supplier contract (phase 2) | **Gate 6** around week 55 |

**Low case:** decisions in week 1, Amadeus access by week 8, AI-assisted velocity holds → pilot around week 26 (mid-April 2027).

**High case:** Amadeus access after week 20, an INPDP refusal or slow answer forces hosting in Tunisia, or velocity is half the assumption → pilot week 52+ (October 2027 or later).

Re-forecast monthly against actual progress.

## 5. Critical path and parallel work
- **Critical path:**
  1. decisions (weeks 1–4);
  2. Amadeus Enterprise access (E1);
  3. Amadeus integration with ticketing;
  4. Gate 3;
  5. UAT and penetration test;
  6. pilot.
- **INPDP authorisation and hosting** are a second critical chain: an unanswered request counts as refused.
- **Runs in parallel with waiting:**
  - all of M1;
  - most of M2;
  - the customer and admin features of M4;
  - localization and compliance tooling.
- **One developer means engineering tasks are sequential.** Parallelism comes from overlapping engineering with external lead times, which is why the external tracks must start in week 1.

## 6. Decision and dependency register
It extends `docs/requirements/open-questions.md` (Q1–Q16). "Week" counts from 2026-10-12. Answers should be recorded back in `open-questions.md` and the ADRs.

### 6.1 Client decisions

| # | Question | Why it matters | Evidence so far | Recommended default | Owner | Needed by | Blocks | If unanswered |
|---|---|---|---|---|---|---|---|---|
| D1 | Legal entity, travel-agency licence (A or B), IATA accreditation? | Legal right to sell; ticketing route | Q14 open; R-13/R-14 | **Answered 2026-10-12:** licensed agency with IATA accreditation; the agency tickets on its BSP. Licence category and number still to send | Client | Week 2 | Pilot, ticketing, legal pages | No pilot |
| D2 | Payment gateway? | Payment architecture | Research: Flouci documents pre-authorization; ClicToPay via bank; Konnect one-step | Flouci first (sandbox now); ClicToPay as alternative | Client + engineering | Week 2 | `PAY-01`, review 1/3 | Payments blocked |
| D3 | Amadeus route and ticketing party? | Booking and ticketing | Self-Service reported closed; Tunisia excluded from Self-Service booking | Amadeus Enterprise via Amadeus Tunisie; consolidator if not IATA | Client | Week 2 (start talks) | `FLT-*` | **Pilot slips month for month** |
| D4 | Pilot product scope? | Effort (+2–3 months for hotels) | Hotels built on mocks | Flights only | Client | Week 2 | Plan | Plan unstable |
| D5 | Hosting location? | INPDP transfer, cloud choice | R-2/R-3 | Azure France Central if counsel clears art. 22; Tunisian host otherwise ([guide §1](ota-blocker-resolution-guide.md#1-hosting-is-azure-possible-and-what-are-the-best-options)) | Client + counsel | Week 4 | `PLT-01..` | Staging slips |
| D6 | Languages at launch? | i18n scope | Market: FR + AR expected | FR primary, AR (RTL), EN | Client | Week 4 | `L10N-*` | Rework |
| D7 | Fees and markups? | Revenue, price display | No fee model | Configurable per product/route; service fee shown separately | Client (finance) | Week 6 | `BIZ-03` | Engine built with zero values |
| D8 | Cancellation and refund policy (agency fee, withdrawal handling)? | Refund liability | ADR 0027 default: no fee; R-12 | Counsel-led; fare rules + fixed agency fee | Client + counsel | Week 12 | `BIZ-04`, `CUS-18`, terms | Terms cannot be written |
| D9 | Availability, RPO and RTO targets? | DR design | `docs/requirements/non-functional.md` TBD | 99.9% / ≤ 5 min / ≤ 4 h | Client | Week 8 | `PLT-09` | Defaults used |
| D10 | Support channels and hours; operational owners (RACI)? | Runbooks, on-call | Q12: email | Email + phone in business hours; named owners | Client | Week 20 | Gate 5 | Pilot unsafe |
| D11 | Identity provider for customers (FR/AR sign-in pages)? | Tenant setup | ADR 0008 Proposed; Entra assumed | Entra External ID, if hosting allows; otherwise revisit | Client + engineering | Week 8 | `AUTH-01` | Sign-in blocked |
| D12 | Pilot audience and volume cap? | Risk control | — | Invite-only, 20–50 bookings/week | Client | Week 30 | Gate 5 | — |
| D13 | Payment methods beyond cards (e-Dinar, wallet)? | Coverage | Gateway-dependent | Cards first; wallet if the gateway offers it at no extra work | Client | Week 12 | `PAY-08` | Cards only |
| D14 | Hotel supplier (phase 2)? | Phase 2 | Hotelbeds has public docs | Start talks after the pilot is scoped | Client | Week 30 | `HTL-*` | Phase 2 later |
| D15 | KPI definitions? | Dashboard and reports | — | Bookings, revenue, margin, failure and refund rates | Client | Week 20 | `ADM-08`, `BIZ-11` | Generic KPIs |

### 6.2 Professional decisions (counsel, tax adviser, bank)

| # | Question | Owner | Needed by | Blocks |
|---|---|---|---|---|
| L1 | INPDP declaration and transfer authorisation (hosting, GDS, airlines); art. 22 nationality of processors | Tunisian counsel | Week 7 filing | Hosting, pilot |
| L2 | Children's data (art. 28) for child and infant passengers | Counsel | Week 20 | Pilot |
| L3 | Withdrawal right vs non-refundable fares (Law 2000-83 art. 30, arrêté 2007 art. 8); is the 2007 arrêté still in force? | Counsel | Week 12 | Terms, refunds |
| L4 | Mandatory information and legal pages text (FR/AR) | Counsel | Week 26 | `CUS-23` |
| L5 | Security audit classification (decree-law 2023-17) and the auditor | Counsel | Week 20 | Gate 5 |
| L6 | E-invoicing (TTN), VAT on fees and commissions, stamp duty | Tax adviser | Week 16 | `BIZ-08` |
| L7 | Paying foreign suppliers in foreign currency; FX exposure (Q5) | Partner bank + counsel | Week 12 | Supplier settlement |
| L8 | Destruction formalities (art. 45) for automated purge | Counsel | Production | `CMP-05` |

### 6.3 Decisions engineering takes
These are recorded in ADRs and revisitable.

| Decision | Default |
|---|---|
| Redirect payment entry mode design | Persist the provider id before redirect; never trust the return URL alone (lookup) |
| Ticketing states | `Ticketing`, `Fulfilled`, `FulfilmentFailed`; capture on ticket issue |
| i18n framework | Angular's built-in `@angular/localize` with locale routing (no new runtime dependency) |
| Alert thresholds | Starting values from the runbooks, tuned in the pilot |
| IaC tooling | Follows the hosting decision |
| Order of admin features | By pilot need (filters, payments list, exports, fee configuration first) |

### 6.4 External dependencies (non-decision)

| Dependency | From | Expected lead time | Status |
|---|---|---|---|
Lead times are **[Assume]** forecasts unless stated.

| Dependency | From | Expected lead time | Status |
|---|---|---|---|
| Amadeus Enterprise sandbox and production credentials, Office ID | Amadeus Tunisie | 8–16 weeks (unverified) | Not started |
| Ticketing arrangement (BSP or consolidator) | IATA / consolidator | Varies | Not started |
| Gateway sandbox and live keys, KYB | Gateway | 3–8 weeks (Flouci states 4–10 business days for card activation after KYB) | Not started |
| INPDP declaration and transfer authorisation | INPDP | 1–3 months (legal deadline 1 month; silence means refusal) | Not started |
| Counsel review of terms and policies | Counsel | 3–6 weeks | Not started |
| Identity tenants | Microsoft (or alternative) | 1–2 weeks once decided | Not started |
| Email provider and domain authentication | Provider + DNS owner | 1 week | Not started |
| Translations FR/AR | Vendor | 2–4 weeks | Not started |
| Penetration test, security audit | Vendors | 2–4 weeks each, plus fixes | Not started |

## 7. UAT, pilot and launch gates (summary)
- **UAT (Gate 4):**
  - P0 backlog done;
  - scripted UAT by client staff covering every customer and staff journey in FR/AR/EN;
  - no open Critical or High defects;
  - counsel-approved texts;
  - staff trained on the runbooks.
- **Pilot (Gate 5):**
  - Production environment with vault-held credentials;
  - INPDP filings accepted;
  - licence and ministry notification evidenced;
  - live gateway and supplier;
  - alerts reach on-call;
  - backup restore tested;
  - penetration test clean of Critical/High;
  - daily reconciliation in place;
  - capped audience.
- **Production (Gate 6):**
  - 4+ pilot weeks with zero unreconciled money and booking success within target;
  - DR drill passed;
  - P1 items done;
  - support rota in place.

The full criteria are in assessment §12 and §17.
