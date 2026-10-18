# INPDP processing inventory (draft for counsel)

**Status:** draft from the code and ADRs, 2026-10-12. **Controller:** the client travel agency (licensed, IATA-accredited). Items marked **[Client]** or **[Counsel]** are to be completed by them. Supports the declaration (Law 2004-63 art. 7) and the transfer-abroad authorisation (art. 50–52); see the [blocker resolution guide §2](ota-blocker-resolution-guide.md#2-inpdp-how-to-do-the-filings-step-by-step).

## 1. Processings (one declaration each, counsel to confirm the split)

| # | Processing | Purpose | Legal basis (to confirm) | Data subjects |
|---|---|---|---|---|
| P1 | Flight bookings | Search, price, book and ticket flights; take payment; send confirmations; handle changes, cancellations and refunds | Contract (art. 29), consent at checkout (art. 27, 47 for disclosure to suppliers) | Bookers (customers) and travellers they enter |
| P2 | Customer accounts | Sign-in, "My trips", saved travellers | Contract; consent | Customers |
| P3 | Staff access and audit | Staff sign-in, permissions, audit of admin and money actions | Legitimate obligations of the controller **[Counsel]** | Agency staff |
| P4 | Marketing (not in the pilot) | Newsletters, offers | Express, specific consent (art. 30) | Customers who opt in |

## 2. Data categories (from the code)

| Category | Fields | Where stored | Retention (ADR 0020, Q9) |
|---|---|---|---|
| Identity of travellers | Legal name, date of birth, gender | `customers` schema (personal-data store) | Last flight + 25 months, then anonymised; abandoned unbooked orders: 30 days |
| Contact of booker | Email, phone | `customers` schema | Same as above |
| Travel documents (sensitive) | Passport/ID number, nationality, expiry, only when the airline requires them | `customers` schema, **encrypted per document** (AES-256-GCM), every access audited | Last flight + 30 days, then crypto-shredded |
| Account mapping | Identity-provider issuer and pseudonymous user id | `customers.Customers` | Until account deletion |
| Bookings and orders | Itinerary, prices, statuses, timeline, supplier references (no names: internal ids only) | `orders`, `flights` schemas | 10 years (accounting, provisional) **[Counsel]** |
| Payments | Gateway transaction ids, amounts, status, card brand and last 4 digits. **No card number or CVV ever** (hosted payment page) | `payments` schema | 10 years (provisional) |
| Notifications | Message type, order reference, delivery status. The email address is read at send time and **not stored** (ADR 0024) | `notifications` schema | Kept with the order records |
| Staff and audit | Staff directory id, roles, actions, IP address and browser for audited actions | `access` schema | Security audit 12 months; money and admin audit with financial records |
| Technical logs and telemetry | Request ids, timings, errors; names, emails, phones, birth dates and document numbers are **never** logged | Monitoring service | 30–90 days |

**Not collected:** religion, health, meal or medical requests, home address, frequent-flyer numbers (Q9). Children's dates of birth are collected for child/infant fares: see art. 28, **[Counsel]**.

## 3. Recipients and processors

| Recipient | Role | Data | Country | Transfer abroad? |
|---|---|---|---|---|
| Amadeus (Amadeus Tunisie / Amadeus IT Group) | Processor / GDS | Travellers' names, dates of birth, gender, contact, documents when required, itinerary | Data centre in Germany **[Client to confirm with Amadeus]** | **Yes** |
| Airlines on each booking | Independent controllers | Same as above (through Amadeus) | Varies by airline | **Yes**, for foreign airlines |
| Payment gateway **[Client: name]** | Processor | Order reference, amount; card data entered on the gateway's own page | Tunisia (expected) | No, if hosted in Tunisia |
| Hosting **[Option A: Microsoft Azure, France Central; Option B: Tunisian host]** | Processor | All of the above at rest | France or Tunisia | **Yes** under option A |
| Customer identity provider (Microsoft Entra External ID, default) | Processor | Email, sign-in data | **[Client: data location chosen at tenant creation]** | Likely yes |
| Staff identity (Microsoft Entra ID) | Processor | Staff identity | **[Client]** | Likely yes |
| Email sending (Azure Communication Services Email, default) | Processor | Email address, message content | Same region as hosting | Under option A |
| Monitoring (Azure Application Insights, default) | Processor | Technical telemetry without personal data | Same region as hosting | Under option A |

## 4. Security measures (summary for the dossier)
- TLS for all traffic; encryption at rest (database) plus per-document encryption of travel documents with keys in a key vault.
- Staff sign-in through the corporate identity provider with mandatory MFA; permission-based access; maker-checker for refunds and legal holds; append-only audit log.
- Customers see only their own orders (ownership checks tested).
- Card data never reaches the agency's systems (hosted payment page).
- Personal data is never written to logs; automated retention and purge with legal holds (ADR 0020). Art. 45 destruction formalities for automated purges: **[Counsel]**.

## 5. Data-subject rights
Access, rectification and objection (art. 32–42) are handled by the agency's privacy owner **[Client: name and contact]**. Tooling: export and rectify in admin-web (backlog `CMP-*`), erasure through the existing purge.
