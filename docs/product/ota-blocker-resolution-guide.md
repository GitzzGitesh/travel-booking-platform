# OTA blocker resolution guide (Tunisia pilot)

**Date:** 2026-10-12. **Companion to:** [assessment](ota-production-readiness-assessment.md), [roadmap §6](ota-delivery-roadmap.md#6-decision-and-dependency-register), [INPDP processing inventory](inpdp-processing-inventory.md).

> **Not legal advice.** Legal points come from desk research of Law 2004-63 and secondary sources. A Tunisian lawyer confirms them before anything is filed or launched.

## 0. What changed on 2026-10-12

| Item | Status |
|---|---|
| D1 Legal entity and licence | **Answered (client):** the client is a licensed travel agency **with IATA accreditation**. The agency is the seller, merchant of record and ticketing party (BSP through its own Amadeus office). No consolidator needed. Still to collect: licence category (A/B), declaration number, company details for the legal pages |
| D2 Payment gateway | **In progress (client):** the client is obtaining the payment API from its provider |
| D3 Amadeus route | **In progress (client):** the client is obtaining Amadeus access |
| D5 Hosting | **Recommendation below (§1):** Azure in an EU region, subject to counsel on art. 22 and the INPDP transfer authorisation; a Tunisian host as the fallback |

## 1. Hosting: is Azure possible, and what are the best options?

### Facts
- **There is no Azure region in Tunisia**, and none is announced. Azure's African regions are in South Africa; the nearest regions to Tunis are in Europe (France Central in Paris, Italy North in Milan, Spain Central in Madrid). [Azure regions list](https://learn.microsoft.com/en-us/azure/reliability/regions-list)
- **Hosting outside Tunisia is a transfer abroad.** Law 2004-63 art. 50–52 requires an INPDP authorisation for every transfer abroad; the INPDP decides within one month and **silence means refusal** (Decree 2007-3004).
- **The transfer authorisation is needed whatever we host on.** Passenger names, dates of birth and documents must go to Amadeus (data centre in Germany) and to foreign airlines to book a flight at all. So the agency files a transfer authorisation in every scenario. Hosting on Azure EU adds one more recipient to the same dossier; it does not create a new kind of filing.
- **Art. 22 is the real open legal point.** It requires the processor and its agents to be Tunisian residents with no criminal record. How this applies to a foreign cloud provider (Microsoft) is a question for counsel. If counsel says it excludes foreign cloud processors, hosting must be in Tunisia.
- **Tunisian hosts exist**: Orange Tunisie (Tier III data centre in Sousse, 2025) with Focus (local "sovereign cloud", Oct 2026), EO Data Center (Enfidha, Tier III design, ISO 27001), TT Cloud (Tunisie Telecom) and Ooredoo Business Cloud. Their claims come from their own pages and trade press, unverified.

### Options

| Option | What it means | Pros | Cons | Verdict |
|---|---|---|---|---|
| **A. Azure, EU region (France Central)** | What the architecture already assumes (ADR 0003, 0031): App Service/containers, Azure SQL, Key Vault, managed identity, Application Insights, ACS Email | No re-architecture; managed backups, patching, TLS and secrets; one developer can run it; close to Amadeus (EU) | Needs the INPDP transfer authorisation (needed anyway); art. 22 interpretation; data stored abroad | **Recommended**, if counsel clears art. 22 |
| **B. Tunisian cloud or data centre** (Orange/Focus, EO Data Center, TT Cloud, Ooredoo) | The same containers and SQL Server on VMs or a local Kubernetes/VM platform | Application data stays in Tunisia; strongest position with the INPDP for the database | We run SQL Server, backups, patching, TLS and secrets ourselves (heavy for one developer); no managed Key Vault/App Insights equivalents; the Amadeus and airline transfer is **still** required | **Fallback** if counsel or the INPDP rules out A |
| C. Azure Local (Azure Stack) in a Tunisian data centre | Microsoft's on-premises Azure, run by a local partner | Azure tooling with local data | No Tunisian partner found; hardware and licensing cost; overkill for a pilot | Rejected |
| D. Split: database in Tunisia, application in Azure | Personal data local, compute abroad | — | Data is still processed abroad (the app reads it), so it does not avoid the transfer; doubles the operations work | Rejected |

**Engineering stance:** the application already runs as two .NET hosts plus SQL Server and Angular builds, with no Azure-only runtime dependency in the code path. We keep it that way (containers, SQL Server, configuration through environment and Key Vault-compatible secrets), so moving from A to B later costs infrastructure work, not application rewrites. We build **one** deployment, not both.

### Decision steps
1. **This week:** the client asks its lawyer two questions in writing: (a) does art. 22 allow a foreign cloud provider (Microsoft, data in France) as processor, given a Tunisian controller and contractual safeguards? (b) can one transfer-authorisation request cover hosting, Amadeus, airlines, email and identity providers?
2. **Week 2–3:** if the answer to (a) is yes, choose A (France Central). If no or uncertain, ask two Tunisian hosts (for example Orange/Focus and EO Data Center) for a quote for: 2 application VMs or containers, SQL Server (licensed, with backups and a replica), TLS, a WAF, monitoring and a 99.9% SLA.
3. **Week 4:** record the choice (ADR); engineering writes the infrastructure for that target only.

## 2. INPDP: how to do the filings, step by step

The **agency (the controller)** files; engineering supplies the facts. The INPDP publishes its forms on its website (inpdp.tn, "Formulaires"; the site was unreachable from our network on 2026-10-12, so download them from Tunisia). The INPDP procedures manual (Feb. 2020) describes a separate form "Autorisation de transfert de données à l'étranger" (section II.4).

| Step | Who | What | When |
|---|---|---|---|
| 1 | Client | Appoint a Tunisian data-protection lawyer (or confirm the agency's lawyer covers it). Name an internal privacy owner at the agency | Week 1 |
| 2 | Engineering | Complete the [processing inventory](inpdp-processing-inventory.md): purposes, data categories, retention, recipients, processors, countries, security measures. A draft exists | Week 1–2 |
| 3 | Client + counsel | Confirm the hosting option (§1) and fill in the processor names and countries in the inventory | Week 3–4 |
| 4 | Client | **Prior declaration** of the processing (art. 7): the "déclaration" form, one per processing purpose (customer bookings; customer accounts; staff access and audit; marketing only if used). Deemed accepted if no objection within one month | File by week 7 |
| 5 | Client | **Transfer-abroad authorisation** (art. 50–52): one request listing each foreign recipient (Amadeus Germany, airlines by booking, Microsoft Azure France if option A, identity provider, email provider), purpose, data categories, and safeguards (encryption, contracts, retention). Attach the processor contracts or data-processing terms | File together with step 4 |
| 6 | Counsel | Children's data (art. 28: guardian consent **and** family-judge authorisation as written): obtain a practical position for child and infant passengers. Until then, the pilot can be **adults only** | Before the pilot |
| 7 | Client | **Follow up before day 30.** Silence means refusal for the authorisation, so chase in writing and keep the filing receipt | Week 8–11 |
| 8 | Engineering | Implement what the filings promise: consent wording at checkout, a privacy notice listing recipients, data-subject requests (access, rectify, object) in admin, retention as declared (already built: ADR 0020) | M2–M3 |
| 9 | Client | Keep the receipts and the authorisation; re-file if a recipient or purpose changes (for example a new hotel supplier) | Ongoing |

**Documents to prepare** (for counsel to confirm): company registration and licence, controller's representative identity, the processing inventory, the privacy notice and consent text, the Microsoft/Amadeus/email-provider data-processing terms, and a short security description (encryption at rest and in transit, access control and audit, backups, retention and purge).

## 3. All blockers and how to unblock them

Ordered by how much they hold up the pilot. "Claude" means engineering does it without waiting.

### 3.1 Critical path (external)

**B1. Amadeus access (D3)**: the client is obtaining it.
1. The agency asks Amadeus Tunisie for **Amadeus Enterprise web services** (not Self-Service, which is reported closed and never allowed booking from Tunisia) for its existing office ID.
2. Ask these questions in writing and send the answers to engineering:
   - Which APIs/products: flight search (low-fare search), pricing, PNR creation, PNR retrieve, cancel, **ticket issuance** (the agency is IATA, so tickets are issued on its BSP), void and refund?
   - Test environment access, the certification process, and the timeline.
   - Can we write **our own reference** into the PNR (a remark) and retrieve or search by it? (Needed for safe reconciliation.)
   - Ticketing time limits, and how queues signal schedule changes.
   - Costs (setup, per-transaction, per-segment) and the contract term.
3. **Meanwhile (Claude):** keep building against the deterministic mock; add ticketing and cancellation to the flight port (FLT-03).

**B2. Payment gateway (D2)**: the client is obtaining it.
1. The agency signs with a Tunisian gateway through its bank (for example Flouci, or ClicToPay via the agency's bank).
2. Questions for the provider:
   - Does it support **pre-authorization then capture**, and **cancel (void)** of an authorization? How long does an authorization hold?
   - Refund API (full and partial)?
   - **Signed** webhooks or server-to-server notifications, and a status lookup API by our order reference?
   - Idempotency (does it reject a duplicate order reference)?
   - Hosted payment page (so card data never touches us), 3-D Secure, TND with 3 decimals?
   - Sandbox credentials now, KYB documents, and the go-live timeline; settlement reports.
3. **Meanwhile (Claude):** build the **hosted-redirect payment entry mode** and the customer return page against the mock (every Tunisian gateway found uses a redirect), and fix TND 3-decimal handling (PAY-04).

**B3. INPDP filings (L1, L2)**: see §2. Start week 1; file by week 7.

**B4. Hosting decision (D5)**: see §1. Decide by week 4.

### 3.2 Needed before the pilot (external, not urgent this month)

| # | Blocker | How to unblock |
|---|---|---|
| B5 | Legal pages and contract information (L4, R-11, R-13): agency identity, licence category and number, prices and validity, withdrawal and refunds, contract languages | Client sends licence details; counsel writes FR/AR texts; Claude builds the pages and the pre-contract information block. Notify the Ministry of Tourism before launch (2007 arrêté, counsel to confirm) |
| B6 | Withdrawal right vs non-refundable fares (L3, D8) | Counsel gives a written position. Claude ships a configurable cancellation policy with the safe default (fare rules + agency fee 0) marked "pending legal confirmation" |
| B7 | Tax: e-invoicing (El Fatoora/TTN), VAT on service fees, stamp duty (L6) | Client's accountant confirms whether invoices for service fees must go through TTN. Until then, no service fee is charged (fee engine with zero values) |
| B8 | Security audit (L5, decree-law 2023-17) | Client asks counsel whether the agency is a classified entity and books an ANCS-certified auditor for ~4 weeks before go-live |
| B9 | Paying Amadeus/airlines from Tunisia (L7) | With BSP, airlines are settled through the agency's IATA BSP account in the usual way; the bank confirms anything paid in foreign currency (Amadeus fees) |
| B10 | Identity provider (D11) | Default: Entra External ID with French and Arabic sign-in pages; include it as a recipient in the INPDP filing. Client creates the tenant when hosting is decided |
| B11 | Email sending domain | Client gives a domain (for example `mail.<agency>.tn`) and access to its DNS for SPF/DKIM/DMARC |
| B12 | Support and operations owners (D10) | Client names who handles booking issues, refunds and incidents, and the support hours. Claude writes the runbooks |

### 3.3 Decided now by engineering (no wait; client may override)

| # | Topic | Default |
|---|---|---|
| D4 | Pilot scope | **Flights only**; hotels after the pilot |
| D6 | Languages | French primary, Arabic (right-to-left), English |
| D7 | Fees and markups | A configurable fee engine, all values zero until the client sets them (and tax is confirmed, B7) |
| D9 | Availability targets | 99.9%, data loss ≤ 5 minutes, recovery ≤ 4 hours |
| D12 | Pilot audience | Invite-only, capped at 20–50 bookings a week |
| D13 | Payment methods | Cards first; wallet only if the gateway gives it at no extra work |
| D15 | KPIs | Bookings, revenue, margin, failure rate, refund rate |
| — | Children in the pilot | Adults only until counsel answers L2 |

## 4. What engineering builds next (no over-engineering)

Only what the pilot needs, in this order, each against mocks until credentials arrive:

1. **Payments for Tunisia:** hosted-redirect entry mode, return page, status lookup, TND 3 decimals (PAY-04), and refusing to start outside Development without a real payment provider (PAY-05).
2. **Ticketing:** `Ticketing` → `Fulfilled` / `FulfilmentFailed` states and capture on ticket issue (FLT-03; ADR for review 3). The agency is IATA, so the agency issues tickets itself.
3. **Operations safety:** replay of stuck background messages (ADM-17) and a booking found after its order was released (ADM-18).
4. **Pricing:** fee engine and price breakdown with zero defaults (BIZ-03/CUS-06).
5. **French/Arabic:** Angular built-in i18n (L10N-01), no new dependency.
6. **Hosting:** infrastructure for the one chosen target, after week 4.

**Not building now:** hotels, B2B, a second payment gateway, multi-region, Kubernetes, a message broker, or anything without a pilot need.

## 5. What two Tunisian OTAs show (public information, 2026-10-12)

Looked at only through public DNS, HTTP headers and the sites' own pages; no checkout was run.

| | Traveltodo | TunisieBooking |
|---|---|---|
| Front | Cloudflare (DNS and proxy); origin servers hidden | Cloudflare (DNS and proxy); origin servers hidden |
| Hosting clues | Assets on a G-Core CDN (`gcdn.co`) under a vendor domain (`boosterbc.net`) | OVHcloud CDN for images (`anycast.me`) and OVH mail: probably OVHcloud (France), unconfirmed |
| Email | Google Workspace | OVH mail; Amazon SES and Zoho verified on the domain |
| Payment gateway | Not named. Cards (Visa/Mastercard logos); deposit of at least 30% then balance; old "card-sight" check (copy of card and ID) | Not named. Cards; deposit online, balance at the hotel; the Tunisian page also lists e-Dinar, postal order, transfer and cash |
| Entity | Tunisian agency (Tunis) | Site run by **Link Tourism Partners Ltd (Malta)**, a franchise of Spring Travel Services (Tunisia); terms in **euros** for foreign customers, with a separate Tunisian site (`tn.`) |

**What we take from it:**
- Neither shows hosting in a Tunisian data centre. Both use a foreign CDN, and TunisieBooking very likely uses European hosting. This supports option A as a market practice, but does **not** prove they hold INPDP authorisations; we still file.
- **Cloudflare (or Azure Front Door) in front** is the norm: WAF, bot protection and DDoS cover. Our plan already has a WAF (security.md).
- **Two entities for two currencies:** TunisieBooking takes euros from foreign customers through a Maltese company and dinars locally. If the client later wants to sell to customers abroad in EUR, that is the precedent: a separate foreign merchant entity (where our kept Stripe adapter fits). Not for the pilot.
- **Deposit/pay-later models** are common for hotels in Tunisia. Not for flights (tickets are paid in full); note for the hotel phase.
- The payment gateway is not disclosed by either; the client's bank and gateway remain the source (B2).

## Sources
- [List of Azure regions (Microsoft Learn)](https://learn.microsoft.com/en-us/azure/reliability/regions-list)
- [Microsoft's first African datacenters (Azure blog)](https://azure.microsoft.com/en-us/blog/microsoft-opens-first-datacenters-in-africa-with-general-availability-of-microsoft-azure/)
- [Law 2004-63 (French, INS copy)](https://www.ins.tn/sites/default/files/2020-04/Loi%2063-2004%20Fr.pdf); [Chapter IV, communication and transfer](https://www.jurisitetunisie.com/tunisie/codes/ce/pd1040.htm)
- [INPDP procedures manual, Feb. 2020 (Council of Europe copy)](https://rm.coe.int/manuel-procedures-inpdp/pdf/1680a297e2); [INPDP forms page](https://www.inpdp.tn/Formulaires.html)
- [Practical guide to Law 2004-63 (DPO Consulting, secondary)](https://www.dpo-consulting.com/fr-fr/blog/loi-tunisienne-sur-la-protection-des-donnees)
- [Orange Tunisia Tier III data centre, Sousse (DCD)](https://www.datacenterdynamics.com/en/news/orange-launches-data-center-outside-sousse-tunisia/); [Orange Tunisie and Focus sovereign cloud](https://www.developingtelecoms.com/telecom-technology/telecom-cloud-virtualization/20922-orange-tunisie-teams-with-focus-to-boost-sovereign-cloud-adoption.html); [EO Data Center](https://www.eodatacenter.com/); [Tunisian cloud overview (web6.tn, secondary)](https://web6.tn/blog/cloud-souverain-tunisie-entreprise/)
- [Traveltodo conditions of sale](https://www.traveltodo.com/condition-vente/); [Traveltodo FAQ](https://www.traveltodo.com/faq/)
- [TunisieBooking legal notice](https://www.tunisiebooking.com/mentions-legales.php); [TunisieBooking payment page](https://www.tunisiebooking.com/paiement.php)
