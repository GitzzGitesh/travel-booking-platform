# Questions for the business

This page lists every question the development team needs the business (Ahlan Trips) to answer before production. Each answer goes back into [`open-questions.md`](open-questions.md), or into the ADR named in the row, and the item is then removed from this page.

Most rows have a **default in the code**. That default is safe: the application already works with it and does nothing irreversible. Each answer replaces a default; none of the defaults block development.

Last updated: 2026-12-28.

## 1. Blocking production: needed before going live

| # | Question | Ref | Default in the code until answered |
|---|---|---|---|
| 1 | **Which Amadeus product:** ~~Self-Service APIs or Enterprise?~~ **Answered 2026-12-28: Enterprise** (Self-Service closed on 17 July 2026) | ADR 0019 R1 | The adapter was written against the Self-Service API shape; it is reworked for Enterprise when the contract and documentation arrive |
| 2 | **Amadeus test (sandbox) API key and secret** | ADR 0019 R2 | Mock flight supplier only |
| 3 | **Amadeus commercial agreement:** production access and pricing for the Enterprise API. **Ticketing answered 2026-12-28:** we hold our own IATA accreditation and an existing Amadeus agency account (used for offline bookings), so we ticket ourselves through BSP | ADR 0019 R3, R4, R7 | None; production is blocked until the Enterprise API contract is signed |
| 4 | **Which payment gateway** (for example ClicToPay, Konnect, Flouci, Paymee or Stripe), and its test credentials | Q14, ADR 0006, ADR 0039 | Mock payment gateway only. A gateway redirect flow is built once the gateway is known |
| 5 | **Can that gateway hold a payment and charge it later** (authorize, then capture)? If it can only charge immediately, do we accept charging before the ticket is issued, with an automatic refund if booking or ticketing fails? | **Q19** | A gateway that can only charge immediately is refused at startup |
| 6 | **Company details:** legal name, licence category and number, and the gateway contract | Q14 | None |
| 7 | **Hosting choice**, and the INPDP (Tunisian data protection authority) steps | Q14, [`../product/ota-blocker-resolution-guide.md`](../product/ota-blocker-resolution-guide.md) | Not decided; this is not blocking development |
| 8 | **Support email address**, used as the reply-to of customer emails | Q12 | One configurable support mailbox; the address is not yet set |

## 2. Money and pricing

| # | Question | Ref | Default in the code until answered |
|---|---|---|---|
| 9 | **Markup and service-fee rates** per product, route, cabin and currency | Q18, ADR 0038 | Zero: no markup and no fee until a rule is proposed and approved |
| 10 | Is the **service fee refunded** when a customer cancels? | Q18 | Yes (`Refunds:RefundServiceFee` = true) |
| 11 | May the **markup stay folded into the fare**, with only the service fee shown separately? Is that legal in every market? | Q18, Q2 | The markup is folded into the fare; the fee is its own line |
| 12 | **Who proposes and who approves** price changes? | Q18 | The Commercial role proposes and Finance approves; one person never approves their own change |
| 13 | Should **TND prices be rounded** (for example to 0.010) so every gateway can charge them? | **Q21** | No rounding. An amount the gateway cannot charge exactly is refused, and the customer is told they were not charged |
| 14 | **Charge currencies:** may we charge in TND (and INR)? In which currency does the gateway settle, and who carries the FX risk? | Q5, ADR 0019 R9 | We charge the supplier's quoted currency and never convert |
| 15 | **Refund thresholds:** above which amount does a refund need a second approver? Do we charge a cancellation fee? | Q11, ADR 0027 | Every refund needs a second approver; no cancellation fee |
| 16 | **Promotions:** which real offers or discounts may the home page show, and who approves them? | Q17 | No discounts are shown |
| 23 | **A booking found after the payment hold was released:** keep it and ask the customer to pay again, or always cancel it at the supplier? | **Q24**, ADR 0040 | Always cancelled at the supplier, never charged; staff may accept it only while the hold is still held |

## 3. Legal and compliance (for counsel)

| # | Question | Ref | Default in the code until answered |
|---|---|---|---|
| 17 | **Consumer and travel law per market:** package travel, price display, cancellation rights | Q2 | Not yet confirmed |
| 18 | **Retention:** the final financial retention period, invoice-name requirements, the basis for cross-border data transfer, minors' data, and document retention per market | Q9, ADR 0020 | Retention rules from ADR 0020, pending counsel |
| 19 | **Legal texts and consent:** the terms of sale (agency fee, withdrawal right, price validity, cancellation and refund), the privacy notice (INPDP, foreign recipients, retention), the cookie policy and whether a banner is needed, the legal notice (legal name, registration and tax IDs, licence and ONTT guarantee, director of publication, host), their languages, and whether terms acceptance is recorded per order | **Q25**, CUS-23, CMP-02 | Draft page shells with no legal wording, marked noindex; no terms checkbox at checkout and no cookie banner |
| 20 | **Languages** besides English | — | English only |
| 21 | **Customer self-service cancellation:** may customers cancel at the supplier themselves, without staff, and for which products and fare types? | **Q22** | Customers only ask; staff cancel. Customers see an indicative refund quote first, which binds nothing |
| 22 | **Itinerary receipt content:** what must the itinerary and e-ticket email legally contain (IATA Resolution 722f, carrier notices, baggage and conditions of carriage)? Is a PDF attachment required, and French and Arabic versions? | **Q23** | An English HTML itinerary and email, labelled "Itinerary"; the airline's e-ticket record is authoritative; no PDF |
| 23 | **Device storage consent:** does the decorative logo intro's `localStorage` flag (`ahlan.intro.v1`, no PII, never sent to the server) need consent in the target markets (ePrivacy, EU/UK), or does it count as strictly necessary? | Q2, ADR 0041 | The flag is written after the first visit's intro; if consent is needed, the intro falls back to `sessionStorage` or is not shown |

## 4. Supplier facts to confirm with Amadeus

These go to Amadeus or the account manager, not to the business itself. The questions are R5, R6, R8 and R10 to R13 in ADR 0019:
- booking idempotency;
- looking up a booking by our reference;
- void and refund windows;
- route and market coverage;
- rate limits;
- how long a priced offer stays bookable (our placeholder is 15 minutes);
- which error codes mean sold out, expired or price changed.

## 5. Defaults Claude decided under delegated authority, for the business to confirm

These are working and recorded in their ADRs. The business can keep them or change them:
- Hotels are not in the launch scope; flights come first (Q1, Q3).
- Combined flight and hotel orders are not at launch (Q7).
- Group bookings (10 or more passengers) and child-only bookings are refused online and sent to support (Q13).
- A supplier booking that is not as agreed goes to staff review; staff decide within the payment-hold deadline (Q15, ADR 0025).
- Releasing a legal hold needs a second approver, and a 30-day grace period applies before the purge (Q16, ADR 0026).
- Customers ask to cancel and see an indicative refund quote; staff complete every cancellation (Q22).
- The itinerary and e-ticket email are English HTML, labelled "Itinerary", with no PDF (Q23).
- A booking found after the payment hold was released is cancelled at the supplier and never charged (Q24, ADR 0040).
- The legal pages are draft shells with no legal wording, kept out of search engines; no terms checkbox and no cookie banner until counsel answers (Q25).
- Replaying an undelivered system message needs the `outbox.replay` permission and a ticket reference, with no second approver (ADR 0040).
