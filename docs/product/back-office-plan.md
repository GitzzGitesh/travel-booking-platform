# Back-office plan: staff, B2B accounts and support

- **Status:** Proposed (2026-12-28). Nothing in this plan is built yet unless marked "exists".
- **Inputs:** the back-office design, its completeness critique and architecture review, the industry and Tunisian compliance research, the legacy Django back office at `D:\backoffice`, `docs/product/ota-requirements-gap-backlog.md`, ADRs 0001–0041 and `docs/quality/failure-scenarios.md` (to F-91).
- **Numbering for follow-up changes:** new ADRs start at 0042, new failure rows at F-92, new open questions at Q26. Each batch adds its own rows when it starts. This plan only reserves them.
- **Marks:** **[unverified]** = a fact we could not check against a primary source. **[confirm: X]** = person X must confirm it before Production use.

## Summary

1. We will build the back office inside the platform we already have. That means admin-web for staff, plus three new modules: **Finance**, **Support** and **Accounts**. We add no new app, server or cloud service.
2. **The pilot is online-only.** Every online ticket gets an invoice, or at least an export, so the accountant and the BSP check never miss a sale.
3. Offline (hand-typed) sales, client balances, receipts and opening balances move from the old tool **together, on one cut-over date**. Until that date they stay entirely in the old tool, so no client's balance is ever split between two systems.
4. B2B clients (agencies and companies) are first served by our staff, as they are today. An agency login comes later, inside the customer website.
5. Support gets a simple case list linked to bookings. Customers can open a case from their booking.
6. The old tool keeps expenses, salaries, supplier payables and hotel contracts, and stays as a read-only archive for 10 years.
7. Before go-live the owner must do three things: **file the El Fatoora (TTN) application, file the INPDP declaration, and back up the old tool**.
8. The accountant must confirm the VAT rates before Production invoices are switched on. Until then the system uses flagged defaults.
9. Amadeus Enterprise is the real gate for the pilot. None of the back-office batches can replace it.
10. Section 6 lists 24 business questions. Each has a default, so the work does not stop while we wait for answers.

---

## 1. Personas and access model

### 1.1 Personas

| Persona | Identity | Where they work | Phase |
|---|---|---|---|
| Operations agent | Entra ID staff tenant, MFA (ADR 0022/0023) | admin-web | now |
| Ticketing agent (works in Amadeus, records issues, voids and reissues) | staff | admin-web | pilot |
| Support agent / support lead | staff | admin-web | pilot |
| Sales / B2B manager | staff | admin-web | cut-over |
| Finance / finance manager | staff | admin-web | pilot (invoices), cut-over (receipts) |
| Auditor (read-only) | staff | admin-web | P1 |
| Administrator | staff | admin-web | now |
| B2C customer | Entra External ID | customer-web | now |
| B2B client served by staff (agency, company or public body) | none: staff act for them | none | cut-over |
| Agency user (AgencyAdmin, Agent, Accountant) | Entra External ID, with membership resolved server-side | agency area inside customer-web | step 2 (BO-20) |

### 1.2 Rules

- **Permissions, not role names.** Code checks permissions only (`StaffPermissions.cs`, 16 today). Roles are bundles in `StaffRoles`, and nobody has a role by default.
- **Add each permission in the batch that first enforces it.** Nothing is added ahead of use (critique 9, 35).
- **Every write** creates an `AuditEntry` in the same transaction, with an `AuditReasons` ticket reference.
- **Maker-checker** follows the pending-change pattern from `RoleChanges` and ADR 0038:
  - the checker is a different staff id from the maker;
  - a pending change expires after 7 days;
  - there is at most one pending change per target.
- **Maker-checker covers:**
  - credit terms and limit changes;
  - moving a client from Blocked back to Active;
  - agency onboarding approval;
  - credit notes proposed by hand (a credit note generated from an already-approved refund case needs no second approval);
  - receipt reversal;
  - disbursements (money paid back to a client);
  - period close;
  - import commit;
  - opening balances;
  - manual ledger adjustments;
  - an offline sale priced below cost;
  - an over-limit credit hold.
- **Small-team fallback.** If a role has only one holder, an Administrator may act as the checker, but it must still be a different person. Each pair named above must be staffable before its batch is switched on (BQ-21).

### 1.3 New permissions, by batch

| Batch | Permissions |
|---|---|
| BO-1 | `customers.read`; `access.staff.read` (the staff directory: names and emails, PII) and `access.staff.manage` (set an Amadeus sign), Administrator only. Review change: the directory first reused `access.grants.read` and `access.grants.request`, but the maker permission must never authorize a direct write, and seeing grants must not imply seeing staff PII |
| BO-2 | `customers.contact.reveal` (needs a reason, audited) |
| BO-3 | `reports.export`, `reports.export.pii` (needs a reason; the row count is audited; this permission is in no role by default) |
| BO-4 | `finance.read`, `finance.invoices.issue`, `finance.credit-notes.propose`, `finance.credit-notes.approve`, `finance.periods.close` |
| BO-5 | `support.cases.read`, `support.cases.work` (`support.cases.supervise` comes in BO-19) |
| BO-6 | `notifications.read`, `notifications.resend` |
| BO-8 | `tickets.manage` |
| BO-10 | `accounts.read`, `accounts.manage`, `accounts.credit.propose`, `accounts.credit.approve` |
| BO-11 | `import.run`, `import.approve` |
| BO-12 | `finance.receipts.record`, `finance.receipts.reverse.approve`, `finance.disbursements.propose`, `finance.disbursements.approve` |
| BO-13 | `sales.offline.record`, `sales.offline.cancel`, `sales.offline.approve` (used for below-cost and over-limit holds) |
| BO-15 | `finance.bsp.reconcile` |
| P1 | `audit.read` |

### 1.4 Role bundles

Each role is listed explicitly (architecture review 14). Privacy, Legal and Commercial are unchanged. Each role gets a new permission only from the batch that adds that permission.

| Role | Permissions |
|---|---|
| Operations | current + `customers.read`, `support.cases.read`, `support.cases.work`, `notifications.read`, `notifications.resend` |
| Ticketing (new) | `orders.read`, `tickets.manage`, `sales.offline.record`, `sales.offline.cancel` |
| Support (new) | `orders.read`, `customers.read`, `customers.contact.reveal`, `support.cases.read`, `support.cases.work`, `notifications.read`, `notifications.resend`, `refunds.request` |
| SupportLead (new, BO-19) | Support + `support.cases.supervise` |
| Sales (new) | `accounts.read`, `accounts.manage`, `accounts.credit.propose`, `sales.offline.record`, `pricing.read`, `pricing.propose`, `finance.read` |
| Finance | current + `finance.read`, `finance.invoices.issue`, `finance.credit-notes.propose`, `finance.credit-notes.approve`, `finance.receipts.record`, `finance.disbursements.propose`, `finance.bsp.reconcile`, `accounts.read`, `reports.export`, `import.run` |
| FinanceManager (new) | Finance + `finance.periods.close`, `finance.receipts.reverse.approve`, `finance.disbursements.approve`, `accounts.credit.approve`, `sales.offline.approve`, `import.approve` |
| Auditor (new, P1) | every `*.read` + `audit.read` + `reports.export`. No writes, no reveal, no `reports.export.pii`. |
| Administrator | every permission **except** `customers.contact.reveal` and `reports.export.pii`, which are granted by role only (architecture review 14). Maker-checker still applies to Administrators. |

### 1.5 B2B agency roles (step 2 only, BO-20)

- **Where they live.** Agency roles are memberships held in Accounts and checked per account. No user can see another account's data.
- **Roles:**
  - AgencyAdmin: users and everything for the account. MFA required.
  - Agent: books, and sees own and branch orders.
  - Accountant: statements, invoices and top-up declarations. MFA required.
- Agency users never see GDS credentials, our IATA number or our cost and markup.

### 1.6 Customer self-service touchpoints

- **Pilot:**
  - help page (exists);
  - "contact us about this booking", which creates a Support case (own orders only);
  - withdrawal request;
  - personal-data request;
  - invoice download on the booking page.
- **Later:**
  - profile (CUS-21);
  - travel request form (leads, BO-17);
  - B2B registration form (BO-20).

---

## 2. Capability catalog

**Legend.**
- **Priority:**
  - P0 = needed for the online pilot;
  - C = needed at the offline cut-over (all C items ship and switch on together);
  - P1 = soon after;
  - P2 = later;
  - out = stays in legacy or goes to accounting software.
- **Status:** E = exists, Pa = partial, N = new.
- **Depends on:**
  - AM = Amadeus Enterprise;
  - GW = payment gateway;
  - ACC = accountant;
  - LAW = lawyer;
  - IATA = BSP files and rules;
  - OWN = product owner;
  - "-" = none.

### 2.1 Booking operations

| Capability | Pri | Status | Depends on | Legacy equivalent |
|---|---|---|---|---|
| Queues: review, awaiting supplier, booked-after-release, cancellations | P0 | E (ADM-01/03/06/18) | - | none |
| Global search: reference, PNR, ticket number, surname, email; filters by date, status, product and channel | P0 | Pa (reference and id only, ADM-09) | - | header search |
| Dashboard: queue counts, today's bookings and failures; later "owed by clients", "cash in hand", "margin this month" | P0 (counts), C (money figures) | N (ADM-08) | - | dashboard |
| Ticketing actions: record, void, reissue; void-window and TTL watch; issuing staff Amadeus sign | P0 | Pa (ADM-16, ADR 0036 alerts) | AM | ticket lines, `Personnel.code_amadeus` |
| Notification log and staff resend | P0 | N | - | MailSortant |
| Refund cases with maker-checker (online) | P0 | E (ADM-05) | AM for real supplier | RemboursementBillet |
| Consumer-protection evidence: pre-contract information version, consent to immediate performance, withdrawal deadline (Tunisian working days), booking confirmation document on request | P0 | N (CMP-02, Q25) | LAW | none |
| Offline sales (flight, hotel, other) with PNR, ticket and EMD numbers, cost, sale price, fee and commission | C | N | - | Dossier, LigneDossier |
| Hotel vouchers for offline hotel lines (print, and email to the hotel) | C | N | - | Voucher, MailSortant |
| Offline refund, residual value and EMD (partial credit note that keeps the agency fee and penalty) | C | N | - | RemboursementBillet |
| Exchanges and reissues, schedule-change queue, recharging an ADM to the responsible agent | P1 | N | AM | residual value |
| PNR and ticket retrieval to prefill an offline item (segments, local times and zones) | P1 | N | AM | none (legacy stores dates only) |
| Quotes, then convert to an offline sale | P1 | N | - | Devis |
| Phone sale for a caller, with a payment link | P1 | N (needs its own ADR) | GW | none |

### 2.2 CRM and customers

| Capability | Pri | Status | Depends on | Legacy equivalent |
|---|---|---|---|---|
| Customer 360 (orders, refunds, cases, notifications) with audited contact reveal | P0 | N (ADM-14) | - | Client page |
| Client accounts (Individual, Company, Agency, PublicBody) with tax ID, RC, aux code, residency, VAT and stamp exemption with authorisation number | C | N | ACC | Client |
| Walk-in party (name only: no ledger, must pay in full) | C | N | - | passager without a client |
| Blocklist and flags with reason and expiry | P1 | N | - | label_blocage |
| Marketing consent and newsletter (import only with proof of consent) | P1 | N (CUS-29) | LAW | Abonne |
| Merge duplicates, loyalty, wallet | P2 | N | - | none |

### 2.3 B2B

| Capability | Pri | Status | Depends on | Legacy equivalent |
|---|---|---|---|---|
| Credit terms (limit, payment days) with maker-checker; status Active, OnHold or Blocked | C | N | ACC, OWN | seuil_credit (warning only) |
| Credit reservation before ticketing (prevents the race between parallel sales) | C | N | - | none |
| Statements and aging, net of withholding certificates; statement email and dunning reminders | C | N | ACC | statement, client balances |
| BSP exposure vs total B2B credit granted (used as a guard on credit changes) | P1 | N | IATA | none |
| Agency registration, review, approve or reject (maker-checker) | P1 | N | LAW (contract) | InscriptionB2B |
| KYC: ONTT licence and category, RNE, matricule fiscal, contract, expiry dates and watch | P1 | N | LAW | none |
| Per-account markup and fee (Pricing scope "account") | P2 (with BO-20) | Pa | - | MargeClient (kept on the account as a note until then) |
| Deposit top-up declared by the agency, matched by Finance | P2 | N | ACC | none |
| Agency area in customer-web, agency users, on-account checkout | P2 | N | AM, ACC, LAW | none |
| Hierarchy (branches, sub-agents), white label, agency API | P2 | N | - | XML IP authorisation |

### 2.4 Support

| Capability | Pri | Status | Depends on | Legacy equivalent |
|---|---|---|---|---|
| Cases: category, priority, links, assignee, status, internal and public notes, age column | P0 | N | - | Demande |
| Categories: booking change, refund, cancellation, complaint, invoice, withdrawal request, personal-data request | P0 | N | LAW | none |
| Customer "contact about this booking" form | P0 | N (help page exists) | - | none |
| Travel request and lead category (visa, group, Umrah, car, tailor-made), with a customer-web form; link to quote and offline sale | P1 | N | - | Demande |
| SLA due times, pause while Waiting, breach watch, escalation, auto-close | P1 | N | - | none |
| Email-to-case, macros in FR, AR and EN, WhatsApp | P2 | N | vendor | none |
| Attachments | P2 | N (needs a blob ADR) | - | none |

### 2.5 Finance

| Capability | Pri | Status | Depends on | Legacy equivalent |
|---|---|---|---|---|
| Tickets and sales CSV export for the legacy BSP check and the accountant | P0 | N | - | BspImport input |
| Effective-dated tax profile per service type (rate; base Full, Fee or Margin; optional FDCST levy, off by default) | P0 | N | ACC | Service, Agence |
| Stamp duty rule per agency, effective-dated: once per invoice, with exemptions | P0 | N | ACC | Agence.timbre, client exemption |
| Invoice per order for online orders on ticket issue; credit notes from refund cases | P0 | N (BIZ-08) | ACC | Facture F and A |
| Gap-free numbering per series and year; date order follows number order; immutable after issue | P0 | N | ACC | core/numbering.py |
| Stored render snapshot (template version plus HTML) for re-printing as issued | P0 | N | - | none (legacy issue 12) |
| Required mentions (Code TVA art. 18-II), amount in words in FR and EN, letterhead, stamp and signature image, exemption number, bank accounts | P0 | N | ACC | Facture print |
| Fiscal periods: close and lock | P0 | N | ACC | Exercice |
| Monthly VAT report: VAT by rate and base, stamp totals, withholding certificates | P0 (pilot), C | N | ACC | none |
| Payments list and settlement view | P0 if card | Pa (ADM-10) | GW | none |
| Receipts (several methods, cheque and bill due dates, "to collect" view), allocation, withholding certificates (IRPP/IS or VAT; TEJ reference) | C | N | ACC | Encaissement |
| Disbursements: money paid back to a client, with maker-checker | C | N | ACC | none (legacy defect) |
| Party ledger (append-only), balances, aging | C | N | - | computed solde |
| Cash session close and deposit slips (moved with receipts) | C | N | - | ClotureCaisse, BordereauVersement |
| Proforma | P1 | N | - | P series |
| BSP import, reconciliation buckets, ADM/ACM register with dispute deadline, remittance calendar | P1 | N (BIZ-06) | IATA | BspImport, BspLigne |
| GL journal export; read-only supplier master with aux codes | P1 | N | ACC (format) | code_aux, Fournisseur |
| El Fatoora (TTN) submission | P1 (filing the application is P0) | N | ACC, LAW, TunTrust | none |
| Chargebacks, gateway settlement matching | P1 | N (BIZ-07) | GW | none |
| Expenses, salaries, purchase orders, supplier invoices and payments, supplier FX transfers | out | - | - | stays in legacy |

### 2.6 Pricing and reporting

| Capability | Pri | Status | Depends on | Legacy equivalent |
|---|---|---|---|---|
| Markup and fee rules with maker-checker | P0 | E (ADR 0038) | Q18 rates | none |
| Change and refund handling fees | P1 | Pa (ADR 0027) | LAW | none |
| Channel scope; promo codes | P2 | N (CUS-26) | - | CodePromo |
| CSV exports: orders, payments, refunds, invoices (no PII columns by default) | P0 | N (ADM-12) | - | CSV everywhere |
| Sales and margin by period, channel, account, staff, airline and article; monthly report | P1 | N (BIZ-11) | - | sales performance, monthly report |
| Receivables aging; BSP remittance forecast | C, P1 | N | IATA | client balances |
| Hotel occupancy and price catalogue reports | out (only while hotel contracts stay in legacy) | - | - | produits reports |
| Look-to-book, funnel, scheduled reports | P2 | N | - | dashboard |

### 2.7 Admin, security and migration

| Capability | Pri | Status | Depends on | Legacy equivalent |
|---|---|---|---|---|
| Staff roles and permissions, managed grants | P0 | E (Access) | - | Profil |
| Staff directory: display name, email, Amadeus sign | P0 | Pa (ids only) | - | Personnel |
| Reference data: agency bank accounts (RIB/IBAN), payment methods, letterhead and legal mentions | P0 | Pa (airports and airlines exist) | - | core/* |
| Per-user print options | P1 | N | - | user print options |
| Audit viewer across modules (contract queries) and export | P1 | Pa (ADM-11) | - | none |
| Supplier enablement flags; job health | P1 | N, Pa (ADM-13, ADM-17) | AM | none |
| Notification templates, CMS | P2 | N | - | siteweb |
| Client import, dry-run then commit (owned by Accounts) | C | N | OWN export | tiers |
| Opening balances per party; carrying the number sequences | C | N | ACC | ReportANouveau |
| Legacy kept read-only as the archive, on durable hosting | P0 (owner action) | n/a | OWN | all |

---

## 3. Architecture

**General rules for the new work.**
- No new host, app, broker or cloud service.
- Each module has its own schema and references other modules only through their contracts.
- Side effects go through the outbox to the Worker.
- Money is stored as `decimal(19,4)` plus `char(3)` currency (ADR 0010). TND is rounded to 3 minor units with `Money.RoundToMinorUnits`, as Pricing does.
- Document dates are local dates in Africa/Tunis; instants are UTC.
- Every write command takes an `Idempotency-Key` backed by a unique index.
- Every new batch extends the architecture tests:
  - new modules reference other modules through contracts only;
  - Domain has no EF dependency;
  - each new contract has only its allowed callers or consumers;
  - every `/api/admin` route has a staff policy;
  - customer routes use a customer policy with an ownership check.

### 3.1 Access (extend, BO-1)

- **New fields.** `StaffMember.DisplayName`, `Email` and `AmadeusSign`, captured from token claims at sign-in. The Amadeus sign is set by an Administrator.
- **Classification (architecture review 6).** Name and email are classified **PII**. They never appear in logs, events or audit before/after summaries. When a staff member leaves, name and email are anonymised once the person is no longer referenced as an open assignee. Ids stay.
- **Directory query.** `IStaffDirectory` returns display names to staff-facing read models only. Other modules store the staff id.
- **As built (BO-1, backend).** The profile is captured at every sign-in (OIDC scopes `profile` and `email`) and on staff tokens, written only when it changed; a missing claim keeps the stored value. The sign is unique (filtered unique index) and audited as `access.staff.amadeus-sign.set` (sign only). The first `IStaffDirectory` consumer is the operations order timeline (`ActorName`). The order search is extended in place (`GET /api/admin/v1/orders/search`): **channel is deferred to BO-13**, because orders have no channel column and every order is online today (ADR 0046 adds it); **status means item status**, because the order status is derived and not stored. The surname lookup goes through `Customers.Contracts.ITravellerOrderLookup` (order ids only). A surname with more than 500 orders is searched the other way round, so the date, status and other terms always apply first: the orders they select, newest first, are checked for the surname 500 at a time, at most 5,000 per request, which then returns a cursor to continue (`surnameMatchesCapped`). Ticket numbers are compared without hyphens and spaces on both sides (the printed `999-1234567890` finds a stored `9991234567890`). Anonymisation of a leaver's name and email is manual (runbook `staff-access.md`) until BO-5.

### 3.2 Customers (extend, BO-2)

- **Email lookup.** Verified: `customers.TravellerSets.ContactEmail` is stored in plaintext under PII classification, and anonymisation sets it to null. The lookup is therefore an indexed, normalised column (`ContactEmailNormalized`), also cleared on anonymisation. **No HMAC key and no backfill job** (critique 33; this answers architecture review 7).
- **Customer 360** is composed in a Customers application handler that calls `Orders.Contracts`. The endpoint stays thin.
- **Contact reveal.** `RevealContact` requires `customers.contact.reveal` and a reason. It returns 403 without the reason, and writes the `AuditEntry` before the value is returned. ADR 0020 does not cover staff contact reveal, and nothing in it forbids it: the story records it.
- **No `RevealDocument`.** ADR 0020 §2 says a document is never returned by the API. Document reveal is dropped (architecture review 3).

### 3.3 Finance (new, schema `finance`; ADR 0042, BO-4 onward)

**Party and tax data**
- `Party` snapshot on each document. It holds the party kind (Customer, Account or WalkIn), name, address, matricule fiscal, residency, exemptions and the `IsPublicBody` flag.
  - It is classified PII. It has its own retention basis: financial records are kept 10 years [confirm: ACC], and the B2C name follows the counsel answer to Q14.
  - This **supersedes ADR 0020 §1 and §6 in part** (architecture review 2): ADR 0042 must say so.
  - Purge: when the related customer data is purged, the snapshot is kept, because it is the legal invoice, but it is excluded from search and from exports without `reports.export.pii`.
- `TaxProfile`: per service type, effective-dated. It holds the rate, the base (Full, Fee or Margin) and an optional levy (FDCST, off by default). Each version has `ConfirmedByAccountant`, and Production issue is refused until the version in force is confirmed.
- `StampDutyRule`: per agency, effective-dated. The default is 1.000 TND, applied once per invoice, never on a proforma. A credit note reverses it consistently.

**Billing input**
- `BillableItem`: a local copy fed by `OrderItemBillable`.
  - Online items become billable on ticket issue. Offline items become billable on Confirmed.
  - The key is `OrderItemId` + kind (unique), so a duplicate event makes one draft.
  - **One invoice per order.** Items billed later get a further invoice on the same order, linked to it (architecture review 19).

**Invoice**
- States: Draft → Issued → PartiallyCredited → FullyCredited. There is no delete and no edit after Issued.
- On issue the system freezes:
  - lines, party snapshot and tax;
  - the template version and the rendered HTML (stored in `finance`; no blob storage needed).
- Reserved for TTN: `EInvoiceStatus` (NotRequired, Pending, Accepted or Rejected).
- The invoice date is the issue date. Future dates are refused. A date before the series' last issued date, or inside a closed period, is refused.

**Numbering**
- `DocumentSequence` (Series, FiscalYear, LastNumber, rowversion).
- Issuing runs `UPDATE … OUTPUT inserted.LastNumber` as parameterised `ExecuteSql`, and in the same transaction inserts the invoice, the ledger entry and the audit entry.
- A rollback undoes the counter, so numbers are gap-free.
- Unique indexes: (Series, FiscalYear, Number) and `IssueIdempotencyKey`. Issuing is serialised per series; this is accepted.

**Credit note**
- States: Proposed → Issued, or Proposed → Rejected or Expired.
- The amount must be ≤ the invoice remainder, checked under the invoice rowversion.
- VAT is reversed only on what is credited. A unit test guards against the legacy "force 0% VAT" bug.

**Settlement (cut-over)**
- `Receipt`:
  - holds method lines with cheque and bill due dates;
  - states: Recorded → Reversed, with maker-checker;
  - is matched to invoices through an `Allocation`, which is limited to `Invoice.OpenAmount` under rowversion.
- `WithholdingCertificate`: type (IRPP/IS or VAT), rate, number, date, amount, TEJ reference and invoice. An expected certificate that has not arrived stays outstanding in aging.
- `Disbursement`: money paid back to a client. It holds method, reference and bank, uses maker-checker, and is settled against a credit balance.

**Ledger, periods and cash**
- `LedgerEntry`: append-only, per party. Accounts and Customers have a ledger; walk-in parties do not.
- `FiscalPeriod`: Open → Closed, with maker-checker.
- `CashSession` and `DepositSlip`: these move with receipts, so cash receipts and the cash count stay in one system (critique 26).

**BSP (BO-15)**
- Records: `BspPeriod`, `BspLine`, `AdmAcm` (with dispute deadline) and the remittance calendar.
- The file parser lives in `Integrations.Bsp`, behind a port (ACL, ADR 0004; architecture review 18).

**El Fatoora (BO-18)**
- The TTN client lives in `Integrations.ElFatoora`, behind a port.
- A timeout leaves the invoice Pending. Reconciliation queries TTN by our invoice number and never resubmits blind.

**Events**
- `PartyBalanceChanged` (open balance, overdue amount), consumed by Accounts.
- `PartyOverdue` and `PartyBackInTerms`.

**Architecture tests**
- Only Finance handles `OrderItemBillable`, which carries the margin base (architecture review 10).
- Only Accounts handles the `Party*` events.

### 3.4 Support (new, schema `support`; ADR 0043, BO-5)

**Case aggregate**
- Reference format: `S{yyyy}{nnnnn}`.
- Fields: category, priority, links (OrderId, CustomerId, AccountId), assignee staff id, `CreatedAt`.
- States: New → Open → Waiting → Open → Resolved → Closed.
  - Resolving needs a resolution code and a note.
  - Closing is manual in P0.
  - Illegal: closing from New or Open, resolving without a note, any change to a Closed case.

**Entries**
- `CaseEntry` is append-only: internal note, customer message or system event.

**Customer-opened cases**
- Use a customer policy, and check ownership through an Orders query contract.
- A duplicate submit with the same idempotency key creates one case.

**Personal data (architecture review 13)**
- Case text is classified PII and is kept out of logs.
- Retention follows the linked order's `RetainUntil` and legal hold, fed by Customers events through the inbox.
- After that date, entry text is anonymised and the case metadata is kept.

**Messages to the customer**
- The text stays in `support`. The notification carries only the case reference and a link ("you have a new reply").

**Later**
- SLA due times, pause while Waiting, auto-close and reopening come in BO-19 (critique 34).

**Build vs buy**
- We build. Buying Zendesk or Freshdesk still needs deep links and a booking-context API, and puts PII in a third system.

### 3.5 Notifications (extend; ADR 0044, BO-6)

- **What changes.** ADR 0024 makes Notifications Worker-only. ADR 0044 **supersedes that part** so the Api can host read-only staff queries `ListNotifications(orderId)` (architecture review 5).
- **Resend.**
  - The Api writes an outbox event `NotificationResendRequested` with a new source key, because the unique key is (source event, kind).
  - The Worker sends a new Notification linked to the original.
  - It is audited.
  - The recipient is still read from Customers at send time, never stored.
  - For the travel documents, reuse `orders.TripDocumentsResendRequested` with `RequestedBy = Staff` (ADR 0053): the customer's own resend already works this way.

### 3.6 Accounts (new, schema `accounts`; ADR 0045, BO-10)

**Account aggregate**
- Type: Individual, Company, Agency or PublicBody.
- Fields: legal name, tax ID, RC, aux code, `Residency` (Resident or NonResident), `IsPublicBody`, VAT and stamp exemption with authorisation number, currency (TND for residents) and an optional `CustomerId`.
- Name and contact are PII. They are covered by the ADR 0042 retention rule, and the purge covers Individual accounts.
- The legacy MargeClient values are kept as a read-only note until per-account pricing arrives (architecture review 16).

**Credit terms and status**
- `CreditTerms`: limit and payment days. Changes are made by `CreditTermsChange`, with maker-checker.
- `CreditStatus` (architecture review 9):
  - Active → OnHold: automatic, on `PartyOverdue`.
  - OnHold → Active: automatic, on `PartyBackInTerms`.
  - Any → Blocked: by staff.
  - Blocked → Active: maker-checker.

**Credit exposure (architecture review 8; critique 3)**
- Accounts keeps a **local copy of the open balance** from `PartyBalanceChanged`.
- It owns **`CreditReservation`** (account, amount, OrderItemId as a unique key). States: Reserved → Consumed (item billed) or Released (item cancelled or expired).
- Exposure = open balance + active reservations.
- `IAccountCredit.Reserve(...)` is a synchronous, idempotent command called by Orders when a Draft offline item is checked before ticketing.
  - **This needs an exception in ADR 0045**, like ADR 0015's checkout exception, because ADR 0002 allows synchronous cross-module calls for queries only.
  - A reservation over the limit returns `RequiresApproval`. The hold and its approval (`sales.offline.approve`) live in Orders. Accounts only answers.
- On-account checkout for agencies (BO-20) reuses `CreditReservation`. It is **not** an `IPaymentProvider`, which avoids ADR 0039 §2 (architecture review 17).

**Agency onboarding (BO-20)**
- `AgencyRegistration`: Submitted → UnderReview → Approved (creates the Account) or Rejected (with a reason). Approval uses maker-checker.
- `KycRecord`, with the Worker job `accounts.watch-kyc-expiry`.

**Import (architecture review 4)**
- `accounts.ImportBatches`: Uploaded → Validated (a dry-run report, no target writes) → Committed (second person) or Discarded.
- A unique index (Source, LegacyRef) makes replays safe.
- The uploaded file is held in the batch row and deleted 30 days after commit or discard. It is PII.

**Contracts**
- `IAccountDirectory`, `IAccountCredit`, `AccountCreated`, `AccountTaxProfileChanged`.

### 3.7 Orders (extend; ADR 0046, BO-13)

**Offline items**
- `Order.Channel` (Online or Offline). The column is added with a default of `Online` (expand/contract).
- `OfflineOrderItem` holds:
  - kind (Flight, Hotel or Other), supplier name, PNR, ticket and EMD numbers;
  - local travel dates and times with IANA zone;
  - `Money` cost, sale, fee and commission;
  - service type code, `AccountId` or walk-in, issuing staff id.
- **Passenger names live in Customers** (`PUT travellers`), never on the item.

**Offline state machine**
- States: Draft → CreditReserved → Confirmed → Cancelled; also Confirmed → PartiallyRefunded and Confirmed → Refunded.
- Illegal:
  - editing once Confirmed;
  - confirming a flight without a ticket number;
  - cancelling once invoiced, unless Finance has published `InvoiceFullyCredited`.
- Every transition goes on the timeline.

**Exception to non-negotiable 3**
- The offline price is authored by staff, audited and invoiced as entered. It never mixes with online pricing.
- A sale below cost needs `sales.offline.approve`.

**Exclusions for the online flow (architecture review 11)**
- ADR 0046 lists every job and query that must filter `Channel = Online`, each with a test:
  - order expiry;
  - abandonment and early purge;
  - payment and booking reconciliation;
  - hold-expiry watch;
  - capture;
  - customer notices;
  - the operations queues.

**Ticketing actions (BO-8)**
- `RecordTicketIssued`, `RecordVoid` and `Reissue` use the ticketing states of ADR 0036. They record the staff Amadeus sign.

**Events**
- `OrderItemBillable`, which carries the margin base and is consumed by Finance only.
- `OfflineItemCancelled`, `RefundCaseExecuted` and `OfflineRefundRecorded`.

### 3.8 Payments (extend, BO-9)

- List with filters, and a settlement export.
- Read-only until the gateway exists.

### 3.9 ADRs to write (each when its batch starts)

| ADR | Title | Batch |
|---|---|---|
| 0042 | Finance module: invoices, credit notes, gap-free numbering, tax profile, stamp rule, party data retention (supersedes part of ADR 0020 §1/§6) | BO-4 |
| 0043 | Support cases: minimal build (buying rejected), PII retention | BO-5 |
| 0044 | Staff notification read and resend in the Api (supersedes part of ADR 0024) | BO-6 |
| 0045 | Accounts module, staff-operated B2B, credit reservation as an approved synchronous command | BO-10 |
| 0046 | Offline sales items in Orders (refines ADR 0005; online-flow exclusions; staff-authored price) | BO-13 |
| 0047 | Legacy import and cut-over (per-module import ownership, opening balances, sequence carry) | BO-11 |
| 0048 | BSP reconciliation adapter and ADM/ACM register | BO-15 |
| 0049 | El Fatoora (TTN) e-invoicing port: signing certificate, fixed IP, async submission | BO-18 |
| 0050 | Agency identity and agency area in customer-web, `/api/b2b/v1` | BO-20 |
| later | PDF library; blob storage for attachments; phone sale with payment link | as needed |

The staff email lookup needs no ADR (§3.2).

---

## 4. Coexistence and migration with the legacy back office

### 4.1 Rules

- **One issuer per number series, always.** On the day a series moves, the legacy series is frozen.
- **One home per client balance.** A client's sales, invoices, receipts and balance move on the same day, or not at all (critique 2, 4).
- **Rule for the pilot (online only):** no online sale without a new-platform invoice (BO-4) or, before that, a row in the tickets and sales export (BO-3).
  - The export uses the column layout of the legacy BSP import, so the legacy BSP check stops showing online tickets as "unknown in sales".
  - **[unverified]** The exact legacy CSV columns must be read from `D:\backoffice\ventes` (BspImport) when BO-3 starts.
- **Online invoices vs legacy invoices.** Online invoices use their own series (for example `W`), so they never collide with the legacy F, P and A series [confirm: ACC, BQ-6].

### 4.2 Phases

1. **Pilot (BO-1 to BO-9).**
   - Online sales are invoiced in the new platform.
   - Offline sales, receipts, balances and cash stay entirely in legacy.
   - The accountant gets the new platform's invoices, VAT report and exports.
2. **Cut-over release (BO-10 to BO-14).**
   - Built behind one configuration switch, `BackOffice:OfflineCutover:Enabled`, which stays off until all five batches are merged and the cut-over date arrives.
   - On the cut-over date:
     1. Import client master data.
     2. Load opening balances per party as of the cut-over date. Legacy open invoices are summarised in each balance, with their legacy references.
     3. Carry the number sequences, or start a new series prefix (BQ-6).
     4. Freeze the legacy F, A and P series.
     5. Switch on offline sales, receipts, cash sessions, statements and credit enforcement **together**.
   - **Blocker:** BQ-12 (hotel contracts, allotments, events). Legacy allotment use and event capacity are computed from legacy sales lines. If the agency still sells them, those sales stay in legacy after cut-over, or they move as a planned products batch first.
3. **After cut-over.** BSP check (BO-15) and GL export (BO-16) replace their legacy equivalents.

### 4.3 What is imported

| Data | Target | Notes |
|---|---|---|
| Clients | Accounts | Type, tax ID, RC, aux code, residency, exemptions with number, credit limit, block note |
| MargeClient | Account note | No pricing rule until BO-20 |
| Bank accounts, payment methods, letterhead | Finance reference data | |
| Suppliers (aux codes only) | Finance supplier master (read-only) | For the GL export (BO-16) |
| Newsletter subscribers | Customers consent (P1) | Only with proof of consent; otherwise dropped |
| Staff Amadeus signs | Access | BO-1 |
| ID document numbers | **not imported** | BQ-15 |
| Open invoices | opening balance per party | The documents stay in legacy |

### 4.4 Stays in legacy or goes to accounting software

- **Stays out of the new platform:**
  - expenses and salaries;
  - purchase orders;
  - supplier invoices, credit notes and payments, including FX transfer records (critique 28: kept out of scope, because supplier payables belong in the accounting software; see BQ-19);
  - hotel contracts, allotments and events (BQ-12);
  - withholding certificates issued to suppliers;
  - the website CMS, until it is decided.
- **Archive.** Legacy stays read-only for 10 years.

### 4.5 Legacy hosting risk (P0 owner action)

- Legacy runs on a free PythonAnywhere tier with SQLite, renewed by hand [unverified: taken from the legacy analysis].
- It holds the 10-year financial archive.
- **Owner action, before the pilot:**
  - take a durable off-site backup now, then weekly;
  - move the read-only archive to paid hosting.
- **Due:** before BO-4 ships.

---

## 5. Delivery plan

**Rules for every batch.**
- One PR per batch.
- Update `docs/progress.md`, the failure catalog (new F rows) and runbooks.
- Regenerate `openapi.admin-v1.json` and the admin client once.
- Extend the architecture tests.
- Run a reviewer agent when the batch touches money, PII or boundaries.

**Pilot critical path.**
- The Amadeus Enterprise connector is planned separately in `docs/progress.md`, then BO-8.
- **The pilot is gated on AM, BO-3 or BO-4, BO-7, and the owner actions in §7**, not on the whole BO list.

| # | Scope (backlog) | Acceptance criteria | New failure rows (test level) | Blocked by |
|---|---|---|---|---|
| BO-1 | **Done (2026-12-28, backend and admin-web; see `docs/progress.md`).** Staff directory (name, email, Amadeus sign, PII); Operations role update; order search by date, item status, product, PNR, ticket number and surname (channel deferred to BO-13); dashboard queue counts (ADM-08 light, ADM-09 part) | Support finds an order by date and status; names never appear in logs or audit summaries; role matrix covered by API tests | F-92 forbidden role on each new endpoint (API) | none |
| BO-2 | Customer 360 in a Customers handler; normalised email lookup; audited contact reveal; no document reveal (ADM-14, ADM-09 email) | Email lookup returns orders; reveal without a reason → 403; reveal audited before the value is returned; anonymisation clears the lookup column | F-93 reveal without reason or permission (API); F-94 lookup column cleared by purge, email never logged (integration) | none |
| BO-3 | Tickets and sales CSV (legacy BSP-import layout); orders, payments and refunds CSV; `reports.export` and `reports.export.pii`; audit viewer through contracts (ADM-11, ADM-12) | Finance exports one day; legacy BSP check accepts the file; no PII columns without `reports.export.pii` and a reason; every export audited with its row count | F-95 export without permission, or PII export without a reason (API) | legacy column layout read from `D:\backoffice` |
| BO-4 | Finance core for online orders: tax profile, stamp rule, invoice per order on ticket issue, credit notes from refund cases, numbering, periods, render snapshot, required mentions, customer invoice download, monthly VAT report (BIZ-08) | Concurrent issues give consecutive unique numbers; closed period and backdating refused; credit note ≤ remainder; re-print matches the issued copy byte for byte; Production issue refused until the tax-profile version is accountant-confirmed; all art. 18-II mentions, plus exemption number and amount in words | F-96 parallel issue stays gap-free (concurrency); F-97 closed period or backdated date (unit); F-98 over-credit (unit and concurrency); F-99 duplicate billable event gives one draft (integration); F-100 VAT reversed only on the credited part (unit) | ADR 0042; ACC for rates (built with flagged defaults) |
| BO-5 | Support module: cases, notes, queue, assignment; customer contact form; withdrawal and personal-data request categories (BIZ-09) | A case links to an order; a customer can open a case only on their own order; every illegal transition unit-tested; case text purged with the order's retention | F-101 IDOR on case creation (API); F-102 duplicate submit creates one case (integration); F-103 case text purged, metadata kept (integration) | ADR 0043 |
| BO-6 | Notification log and resend (CUS-16) | Resend sends once per key; audited; Api writes only an outbox event | F-104 double-click resend sends one email (integration) | ADR 0044 |
| BO-7 | Consumer-protection evidence on each order: pre-contract information version, consent to immediate performance, withdrawal deadline on a Tunisian working-day calendar, booking confirmation document on request (CMP-02, Q25) | Every online order stores the information version and the consent; deadline correct across holidays; withdrawal case gets a 10-working-day refund due date | F-105 order without a consent record cannot be paid (API); F-106 deadline over a public holiday (unit) | LAW (Q25; built with BQ-14 default) |
| BO-8 | Ticketing actions and void window through Amadeus; issuing staff sign (ADM-16) | Void after the window refused; an unknown outcome is reconciled, not resubmitted | F-107 void timeout (contract suite) | AM |
| BO-9 | Payments list and settlement export (ADM-10, BIZ-05), or online receipts if the pilot takes no cards (BQ-4) | Daily settlement export matches captures and refunds | F-108 duplicate settlement line (integration) | GW or BQ-4 |
| BO-10 | **Cut-over release:** Accounts module, residency, public-body flag, exemptions, credit terms with maker-checker, credit status, balance copy, credit reservation | Self-approved credit change refused; Blocked → Active needs a checker; OnHold set and cleared by events; parallel reservations never exceed the limit | F-109 self-approval (unit and API); F-110 parallel approvals apply once (concurrency); F-111 parallel reservations over the limit (concurrency) | ADR 0045 |
| BO-11 | **Cut-over release:** client import (Accounts), dry-run then commit | Replay creates no duplicates; dry-run writes nothing; commit needs a second person; file deleted after 30 days | F-112 replay (integration); F-113 one malformed row rejects the batch (unit) | ADR 0047; owner's export file |
| BO-12 | **Cut-over release:** receipts, allocation, withholding certificates by type, disbursements, ledger, statements, aging, cash sessions and deposit slips, statement email and dunning | Allocation ≤ open amount; overdue party set OnHold; a missing expected certificate stays outstanding; disbursement needs a checker | F-114 parallel over-allocation (concurrency); F-115 receipt reversal or disbursement self-approval (API) | BO-4, BO-10 |
| BO-13 | **Cut-over release:** offline sales in Orders: Draft → reserve credit → Confirmed with ticket number; vouchers; offline refund and EMD; online-flow exclusions | Confirmed item cannot be edited; Blocked account refused; over-limit and below-cost sales held for approval; every online job ignores offline orders; partial credit keeps fee and penalty | F-116 edit after confirm or invoice (unit); F-117 over-limit hold (API); F-118 offline order touched by an online job (integration) | ADR 0046; BO-10 |
| BO-14 | **Cut-over release:** opening balances, sequence carry, legacy series frozen, switch on | Commit needs a second person; balances equal the legacy aging report on the cut-over date; switch-on enables BO-10 to BO-13 together | F-119 double commit (integration) | ACC; cut-over date (BQ-6); BQ-12 |
| BO-15 | BSP import, reconciliation, ADM/ACM register with dispute deadlines, remittance calendar, BSP exposure vs B2B credit (BIZ-06) | Four buckets as in legacy plus ADM deadlines; a credit change above the exposure guard warns the checker | F-120 unknown ticket or amount mismatch goes to an exception (unit) | ADR 0048; IATA sample file and rules (BQ-13) |
| BO-16 | GL journal export; read-only supplier master with aux codes | The accountant's software imports one month | F-121 export re-run gives identical totals (integration) | ACC format (BQ-9) |
| BO-17 | Quotes and proforma; travel requests and leads (customer-web form); convert to an offline sale; PNR prefill from Amadeus | A quote converts once; prefill keeps local times and zones | F-122 double conversion (integration) | BO-13; AM for prefill |
| BO-18 | El Fatoora (TTN) submission | Pending → Accepted; a timeout is reconciled, never resubmitted | F-123 TTN timeout without resubmission (integration) | ADR 0049; ACC, LAW, TunTrust certificate, fixed IP |
| BO-19 | Support SLA and escalation, SupportLead role, blocklist, marketing consent, sales and margin reports, dashboard money figures, per-user print options | SLA pauses while Waiting; breach flagged once | F-124 SLA breach flagged twice (unit) | BO-5 |
| BO-20+ | Agency registration, KYC, agency area, on-account checkout, per-account pricing | Per ADR 0050 | to be defined | BQ-1, BQ-2, BQ-3; ADR 0050 |
| later | Phone sale with payment link; exchanges and schedule-change queue; chargebacks | own ADRs | to be defined | GW, AM |

---

## 6. Business questions

When answered, each goes to `docs/requirements/open-questions.md` (Q26 onward) and to `docs/requirements/business-questions-checklist.md`. Each question has the default the code uses until it is answered.

| # | Question | Recommended default | Who answers |
|---|---|---|---|
| BQ-1 | B2B model: wallet, credit or both? Payment terms? Who approves limits? | Credit only, 30 days, FinanceManager approves, no wallet | Product owner |
| BQ-2 | Is corporate (travel policy, approvers) a target segment? | No: corporates are Company accounts with no policy features | Product owner |
| BQ-3 | When does the agency portal launch, and on which identity? | Step 2 after the pilot, same Entra External ID tenant | Product owner |
| BQ-4 | Pilot payment method: card through a gateway, bank transfer, or at the counter? | Card when the gateway is ready; until then bank transfer recorded as a receipt | Product owner |
| BQ-5 | VAT on the ticket service fee and commission: 7% or 19%? | 19% on fee and commission (from the legacy seed; `Agence.taux_tva` = 7 is unused), 0% on fare and taxes; flagged unconfirmed | Accountant |
| BQ-6 | Cut-over date and numbering: carry the counters or start a new series? Separate series for online invoices? | First day of a month after the pilot; counters carried; online series `W` | Accountant |
| BQ-7 | Is "VAT on margin" valid for packages and hotels abroad? Is FDCST (1%) due? | Margin mode available but unconfirmed; FDCST configured off | Accountant |
| BQ-8 | El Fatoora: is the TTN application filed (proof kept)? Does it cover B2C invoices and credit notes? | Owner files now; credit notes treated as TEIF documents; HTML or paper while onboarding | Accountant, Lawyer |
| BQ-9 | Which accounting software takes the GL export, and in what format? | CSV journal with aux codes | Accountant |
| BQ-10 | Retention of financial records: 10 years? Rules for the invoice name of B2C buyers (Q14)? | 10 years; party snapshot kept, excluded from search after the customer purge | Accountant, Lawyer |
| BQ-11 | Withholding base on ticket invoices (full amount or fee only)? Which clients trigger the 25% VAT withholding? | Full invoice amount; public bodies flagged by hand | Accountant |
| BQ-12 | Are hotel contracts, allotments and events still sold? | They stay in legacy, and so do their sales (blocks cut-over until answered) | Product owner |
| BQ-13 | BSP: legacy (Res 818g) or NewGen rules? Remittance cycle? Can we get a sample billing file? | Twice monthly; CSV import as in legacy | Product owner (asks IATA BSP Tunisia) |
| BQ-14 | Can the 10-working-day withdrawal right be excluded for non-refundable fares, and with what wording? | Record consent to immediate performance on every order (with Q25) | Lawyer |
| BQ-15 | Are legacy ID document numbers needed? | Not imported | Product owner |
| BQ-16 | Is the INPDP declaration filed? Is transfer authorisation needed for Azure EU, Amadeus and email? | Owner files both before go-live | Lawyer |
| BQ-17 | Which clients are exempt from stamp duty? | Only those with an exemption number recorded | Accountant |
| BQ-18 | Is a "note d'honoraires globale" needed instead of an invoice for B2C? | Invoice for every order | Accountant |
| BQ-19 | Should supplier FX transfers be traced (BCT current transfers)? | Out of scope; kept in the accounting software | Accountant |
| BQ-20 | Is the online-sales notification to the Ministry of Tourism (arrêté 9 Aug 2007 art. 11) filed? | Owner files before go-live | Lawyer |
| BQ-21 | Can each maker-checker pair be staffed (two finance people)? | Administrator acts as checker, never the same person | Product owner |
| BQ-22 | Helpdesk build vs buy? WhatsApp at launch? | Minimal build, email and web form only | Product owner |
| BQ-23 | Agency ONTT category, guarantee amount, and rules on resale to other agencies | Assume category A; B2B agencies must show their own licence | Lawyer |
| BQ-24 | Does Amadeus Enterprise give void, reissue and queue access for our office? | Assumed yes; BO-8 waits for it | Amadeus |

---

## 7. Compliance notes for Tunisia

**How sure each point is.**
- [V] = checked against the primary text, or against an authoritative secondary source.
- [S] = secondary or press sources only.
- [K] = known but not checked.

Several government sites could not be reached, so some official texts are unchecked.

| Topic | Rule (status) | Effect on the plan | To confirm by |
|---|---|---|---|
| Invoice mentions | Code TVA art. 18-II: date, client identity, address and matricule fiscal, our matricule fiscal, price excluding VAT per line, VAT rate and amount. An invoice is due to anyone who asks. [V] | BO-4 acceptance criteria | Accountant |
| Numbering penalties | 250–10,000 TND for missing mentions; 50–1,000 TND per unnumbered invoice. [S] Article number not found. | Gap-free numbering per series and year | Accountant |
| Stamp duty | 1.000 TND per invoice since LF 2023; export invoices exempt; the LF 2026 sliding scale applies only to large retail stores. [V]/[S] | `StampDutyRule` | Accountant |
| VAT on tickets | The fare is exempt (Tableau A 7b). VAT is due on agency service fees and carrier commission (art. 6; LF 2008 art. 20). [V] The rate (7% or 19%) is unclear. | BQ-5; Production issue gated | Accountant |
| VAT at 7% | Hotel stays sold by agencies (Tableau B II.20), domestic excursions (II.19), domestic transport (II.2). Agency business with hoteliers for non-resident stays is exempt. [V] | Tax profile per service type; residency | Accountant |
| Withholding | IRPP/IS 1.5% on payments ≥ 1,000 TND including VAT [V]; certificates on TEJ since 2026 [S]; public bodies withhold 25% of VAT (art. 19 bis) [V] | Certificate types, `IsPublicBody`, aging | Accountant |
| El Fatoora | LF 2026 art. 53: from 1 Jan 2026 all service providers. Providers with no proof of having applied face 100–500 TND per invoice, capped at 50,000 TND. Paper is allowed while an application is pending (Note commune 2/2026). [V] Outages and a possible 2027 generalisation reported. [S] | **P0 owner action: file and keep proof**; invoice snapshot ready for TEIF; BO-18 | Accountant, Lawyer |
| Retention | 10 years for accounting and tax records (CDPF art. 62). [K] | Immutable documents; PII anonymised around them | Accountant |
| Online sales by agencies | Arrêté of 9 Aug 2007: art. 6 information (category, declaration number, price validity, withdrawal terms); art. 8 withdrawal; art. 9 confirmation within 10 days; art. 11 notify the Ministry; art. 12 security audits. [S] Is it still in force? | BO-7; BQ-20 | Lawyer |
| Consumer law | Loi 2000-83 art. 25 (pre-contract information), art. 29 (transaction document in 10 days), art. 30 (withdrawal within 10 working days, refund within 10 working days), art. 32 (exceptions; no explicit exemption for travel), art. 35 (unavailability notice 24 h before). [V] | BO-7; withdrawal case category | Lawyer |
| Data protection | Loi organique 2004-63: prior INPDP declaration (art. 7) [K]; INPDP authorisation for every cross-border transfer (art. 52) [K]/[S]; a draft new law (fines up to 200,000 TND) not adopted as far as found [S] | **P0 owner action**; Support and Finance PII retention; B2B contract data clauses | Lawyer |
| Payments between residents | In TND only (exchange law). [K] BCT circular 2026-10: payment institutions operate in TND, inside Tunisia. [S] | TND-only accounts for residents; gateway choice (ADR 0006) | Lawyer, bank |
| BSP Tunisia | Possibly still on legacy rules (NewGen "final wave", Res 812). Money is due when the ticket is issued (§6.2.3.2) and held in trust. Full liability for issues under our code (§8.3). [V] Twice-monthly remittance; minimum security 50,000 TND. [S] | Credit reserved before ticketing; exposure guard; BO-15 | Product owner (with IATA) |
| Sub-agents | Every ticket is issued under our code; GDS credentials are never shared; a B2B agency needs its own ONTT licence. [K]/[S] | KYC in BO-20; no GDS access for agencies | Lawyer, IATA |
| Agency licensing | DL 73-13, amended by loi 2006-33; category A and B capital and guarantee (OECD 2023, 2019 data). [S] | BQ-23 | Lawyer |

---

## Appendix A: sources

**Primary texts (read)**
- KPMG Tunisie, Circulaire fiscale #2, Feb 2026 (e-invoicing): https://assets.kpmg.com/content/dam/kpmgsites/tn/pdf/circulaires-fiscales/Circulaire%20fiscale%20f%C3%A9vrier%202026%20final.pdf.coredownload.inline.pdf
- Code TVA, consolidated 1 Jan 2022: https://chaexpert.com/documents/Code%20de%20la%20taxe%20sur%20la%20valeur%20ajout%C3%A9e%202022.pdf
- Loi 2000-83: https://www.cmf.tn/sites/default/files/pdfs/reglementation/textes-reference/loi_2000-83_090800_fr.pdf
- IATA Resolution 812: https://www.iata.org/contentassets/6a46e072439a44fd9d88f2e3ccfb8a22/reso_812.pdf

**Tax and e-invoicing**
- PwC, withholding taxes: https://taxsummaries.pwc.com/tunisia/corporate/withholding-taxes
- PwC, other taxes: https://taxsummaries.pwc.com/tunisia/corporate/other-taxes
- Deloitte on LF 2026: https://blog.avocats.deloitte.fr/tunisie-les-principales-mesures-de-la-loi-de-finances-pour-2026/
- La Presse, 7 Jan 2026: https://www.lapresse.tn/2026/01/07/tout-comprendre-a-la-facture-electronique-qui-simpose-en-tunisie-en-2026/
- AllAfrica, Mar 2026: https://fr.allafrica.com/stories/202603180120.html
- managers.tn: https://managers.tn/2026/03/23/commercants-fournisseurs-agriculteurs-3-nouvelles-regles-fiscales-qui-vous-concernent-directement/
- copeps.fr: https://copeps.fr/actualites/non-assujetti-a-la-tva-tunisie/
- webmanagercenter, TEJ: https://www.webmanagercenter.com/2026/01/25/560572/plateforme-tej-tunisie-mode-demploi-guide-pratique-2026/
- VATupdate: https://www.vatupdate.com/2026/01/01/tunisia-2026-electronic-invoicing-el-fatoora-ttn-compliance-guide-for-service-providers/

**Travel regulation**
- OECD Competition Assessment Review Tunisia 2023, ch. 11: https://www.oecd.org/fr/publications/2023/06/oecd-competition-assessment-reviews-tunisia-2023_bd69895b/full-report/component-11.html
- Arrêté of 9 Aug 2007: https://www.webmanagercenter.com/2007/08/30/32456/les-regles-applicables-a-l-exercice-d-activite-d-agences-de-voyages-par-internet/
- Category A specification: https://www.tourisme.gov.tn/wp-content/uploads/2024/12/6.2.CahierchargesAFr.pdf (unreachable from this machine)

**Data protection**
- ksandk.com: https://ksandk.com/privacy-review/map/tunisia/
- AllAfrica, Jul 2025: https://fr.allafrica.com/stories/202507210438.html
- AllAfrica, Aug 2025: https://fr.allafrica.com/stories/202508050456.html
- BusinessNews, 18 Feb 2026: https://businessnews.com.tn/2026/02/18/arp-audition-autour-du-projet-de-loi-sur-la-protection-des-donnees-personnelles/1388983/

**Payments**
- La Presse on BCT circular 2026-10: https://www.lapresse.tn/2026/09/27/bct-de-nouvelles-regles-pour-les-etablissements-de-paiement/
- BusinessNews on the same circular: https://businessnews.com.tn/2026/09/26/paiement-digital-la-bct-durcit-les-regles-dun-marche-qui-peine-encore-a-detroner-le-cash/1420291/

**IATA and the industry**
- IATA BSP remittance changes: https://www.iata.org/contentassets/2e17a392af2549e688bf04aa8065a05b/recent-changes-to-bsp-remittance-rules.pdf
- BSPlink agent manual: https://www.bsplink.iata.org/bsplink14/entrada/_manuals/BSPlink_Manual_Agents.pdf
- Amadeus Agency Manager: https://amadeus.com/en/portfolio/retail-travel-agencies/agency-manager
- Juniper modules (corporate, branch offices, accounting): https://ejuniper.com/en/products/juniper-booking-engine/modules/corporate/
- Vendor pages on B2B wallet and credit (vendor claims, not independent): https://phptravels.com/b2b-agent-wallet, https://dmcquote.com/guides/b2b-portal-wallet-and-credit-limit

**Legacy back office**
- `D:\backoffice\docs\ANALYSIS.md`
- `D:\backoffice\core\models.py`
- `D:\backoffice\tiers\models.py`
- `D:\backoffice\ventes\models.py` (lines 25–162 VAT modes, 438 RemboursementBillet, 472–500 BspImport, 575 InscriptionB2B)
- `D:\backoffice\tresorerie\models.py` (lines 17–32 numbering)
- `D:\backoffice\core\numbering.py`
- `D:\backoffice\core\management\commands\seed.py`

**This repository**
- ADRs 0002, 0005, 0010, 0015, 0020, 0022, 0024, 0036, 0038, 0039
- `src/backend/Modules/Customers/Modules.Customers/Domain/OrderTravellerSet.cs` (`ContactEmail` in plaintext, nulled on anonymisation)
- `docs/product/ota-requirements-gap-backlog.md`

## Appendix B: review notes

**Applied in full**
- Architecture review: 1–15 and 16–21.
- Completeness critique: 1–35 and 37–40.

**Where the reviews changed the plan**

| Review point | Applied as |
|---|---|
| Architecture review 1 | Money is `decimal(19,4)` (§3) |
| Architecture review 2 | ADR 0042 supersedes part of ADR 0020 |
| Architecture review 3 | Document reveal dropped |
| Architecture review 4 | Import is owned by each module |
| Architecture review 5 | ADR 0044 supersedes part of ADR 0024 |
| Architecture review 8 | Credit exposure: balance copy plus reservation in Accounts, hold in Orders |
| Architecture review 12 | `reports.export.pii` |
| Architecture review 16 | Per-account pricing deferred to BO-20 |
| Architecture review 17 | On-account settlement is a credit reservation, not a payment provider |
| Critique 1 | BO-3 export and BO-4 online invoices come before any B2B work |
| Critique 2 and 4 | Offline bundle is one cut-over release behind one switch |
| Critique 3 | Credit is reserved before ticketing, in step 1 |
| Critique 5 | Amadeus named as the pilot gate |
| Critique 7 | Filing the TTN application is a P0 owner action |
| Critique 9 and 35 | Permissions added per batch |
| Critique 26 | Cash close moves with receipts |
| Critique 33 | Verified that email is plaintext, so the HMAC lookup was dropped |
| Critique 34 | SLA engine moved to BO-19 |

**Applied in part, or with a different solution**

- **Critique 36 (too many ADRs).**
  - Agreed:
    - the separate module-map ADR is merged into the module ADRs;
    - the email-lookup ADR is dropped;
    - the BSP, TTN and agency ADRs are written only when their batch starts.
  - Not agreed: merging the Notifications change into another ADR. The architecture review shows that ADR 0024 must be partly superseded, and an accepted ADR can only be changed by a new one. So ADR 0044 stays.
  - Result: nine ADRs, written one at a time, instead of ten up front.
- **Architecture review 8 (where the credit hold lives).**
  - The hold and its approval stay in Orders, under `sales.offline.approve`. Accounts only answers `Reserve`.
  - `Reserve` is a synchronous cross-module **command**. ADR 0002 and ADR 0015 allow that only with an ADR, so ADR 0045 must record it as an approved exception. That is preferred to an asynchronous reservation, because staff need the answer before they issue the ticket in Amadeus.
- **Architecture review 2 (purging party data).**
  - We do not delete the party name from an issued invoice. It is the legal document, and deleting it would break the 10-year record.
  - Instead the snapshot is excluded from search and from non-PII exports once the customer data is purged. Counsel decides via Q14 and BQ-10.
- **Critique 26 (cash).** Of the two options offered, we chose to move cash session close and deposit slips with receipts, not a daily cash export, so the cash count and the receipts are never in different systems.
- **Critique 28 (supplier FX transfers).** Kept out of scope, with the reason recorded (§4.4, BQ-19): supplier payables belong in the accounting software.

**Rejected**
- None of the review points was rejected outright.
- Two design items were removed because of the reviews:
  - the HMAC email lookup and its backfill (§3.2);
  - `RevealDocument`, which contradicts ADR 0020 §2.

**Not verified**
- The legacy BSP CSV column layout (needed for BO-3).
- Legacy hosting details.
- Every compliance point marked [S] or [K].
- Whether the 2007 arrêté is still in force.
- Whether Tunisia is still on legacy BSP rules.
