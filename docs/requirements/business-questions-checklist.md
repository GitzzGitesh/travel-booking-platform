# Questions for the business

This page lists every question the development team needs the business (Ahlan Trips) to answer before production. Each answer goes back into [`open-questions.md`](open-questions.md), or into the ADR named in the row, and the item is then removed from this page.

Most rows have a **default in the code**. That default is safe: the application already works with it and does nothing irreversible. Each answer replaces a default; none of the defaults block development.

Last updated: 2027-01-02. Problems found and not fixed yet are in [`../quality/known-issues.md`](../quality/known-issues.md).

**Needed first, before Staging:** the issuer details printed on tickets and vouchers (CQ-5, Q30) and the public website address (CQ-7, Q32).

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
| 16 | **Promotions:** which real offers or discounts may the home page show, and who approves them? | Q17 | No discounts are shown on the home page. Promo codes exist since C7 (CQ-8, Q33), and none is published |
| 23 | **A booking found after the payment hold was released:** keep it and ask the customer to pay again, or always cancel it at the supplier? | **Q24**, ADR 0040 | Always cancelled at the supplier, never charged; staff may accept it only while the hold is still held |

## 3. Legal and compliance (for counsel)

| # | Question | Ref | Default in the code until answered |
|---|---|---|---|
| 17 | **Consumer and travel law per market:** package travel, price display, cancellation rights | Q2 | Not yet confirmed |
| 18 | **Retention:** the final financial retention period, invoice-name requirements, the basis for cross-border data transfer, minors' data, and document retention per market | Q9, ADR 0020 | Retention rules from ADR 0020, pending counsel |
| 19 | **Legal texts and consent:** the terms of sale (agency fee, withdrawal right, price validity, cancellation and refund), the privacy notice (INPDP, foreign recipients, retention), the cookie policy and whether a banner is needed, the legal notice (legal name, registration and tax IDs, licence and ONTT guarantee, director of publication, host), their languages, and whether terms acceptance is recorded per order | **Q25**, CUS-23, CMP-02 | Draft page shells with no legal wording, marked noindex; no terms checkbox at checkout and no cookie banner |
| 20 | **Languages** besides English | — | English only |
| 21 | **Customer self-service cancellation:** may customers cancel at the supplier themselves, without staff, and for which products and fare types? | **Q22** | Customers only ask; staff cancel. Customers see an indicative refund quote first, which binds nothing |
| 22 | **Itinerary receipt content:** what must the itinerary and e-ticket email legally contain (IATA Resolution 722f, carrier notices, baggage and conditions of carriage)? Is a PDF attachment required, and French and Arabic versions? | **Q23** | An English HTML itinerary and email, labelled "Itinerary"; the airline's e-ticket record is authoritative. Since C5 the same content is also an English PDF, attached and downloadable (CQ-5, Q30, ADR 0053) |
| 23 | **Device storage consent:** does the decorative home page intro's `sessionStorage` flag (`ahlan.intro.v2`, no PII, never sent to the server, gone when the tab closes) need consent in the target markets (ePrivacy, EU/UK), or does it count as strictly necessary? | Q2, ADR 0055 | The flag is written when the intro starts; if consent is needed, the intro is not shown |

## 4. Supplier facts to confirm with Amadeus

These go to Amadeus or the account manager, not to the business itself. The questions are R5, R6, R8 and R10 to R13 in ADR 0019:
- booking idempotency;
- looking up a booking by our reference;
- void and refund windows;
- route and market coverage;
- rate limits;
- how long a priced offer stays bookable (our placeholder is 15 minutes);
- which error codes mean sold out, expired or price changed;
- whether a search can return a flight that has already left, or a same-day return that leaves before the outbound lands (we refuse both ourselves), and how close to departure a ticket can still be issued (we stop selling 4 hours before, Q36).

## 4b. Back office (from the back-office plan, 2026-12-28)

The full context is in [`../product/back-office-plan.md`](../product/back-office-plan.md) section 6. Each answer moves to [`open-questions.md`](open-questions.md) (Q26 onward).

| # | Question | Default in the code until answered | Who answers |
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
| BQ-25 | Amadeus sign format: 2 to 8 letters or digits, unique among staff? (BO-1) | Yes: `^[A-Z0-9]{2,8}$`, stored upper-case, unique | Product owner with Amadeus (AM) |
| BQ-26 | Time zone of the back-office order search by created date (BO-1) | UTC, labelled as UTC; Africa/Tunis can come later | Product owner |
| BQ-27 | Will the staff Entra tenant issue the optional `email` claim to the admin-web sign-in? (BO-1) | Fall back to `preferred_username` when it is an address, otherwise no email | IT (tenant administrator) |
| BQ-28 | How long are a leaver's staff name and email kept? (BO-1) | Removed by hand under the staff-access runbook once the leaver ticket closes; automatic with BO-5 | Lawyer |
| BQ-29 | May Operations search orders by traveller surname, and must those lookups be audited? (BO-1) | Yes, through `customers.read`; lookups are not audited, like other order reads | Lawyer |

## 4c. Customer site (from the customer-site plan, 2026-12-31)

The full context is in [`../product/customer-site-plan.md`](../product/customer-site-plan.md) section 2.2. Each question gets the next free Q number in [`open-questions.md`](open-questions.md) when its chunk is built.

| # | Question | Default in the code until answered | Who answers |
|---|---|---|---|
| CQ-1 (Q26) | Account data retention: kept until deletion, or an inactivity purge? Is a self-service account closure needed? (C1) | Kept until the customer deletes it; closure through Help | Counsel |
| CQ-2 (Q27) | Marketing and saved-traveller consent wording. Must a contact email be verified before any marketing send? Are minors allowed as saved travellers on the booker's consent? (C1) | Draft wordings (`*-2026-12-draft1`); no verification (no sender exists); minors allowed on the booker's statement | Counsel |
| CQ-3 (Q28) | External ID user flow: email one-time code or password, social providers. May a display name be collected? (C1, C2) | Display name optional, on our account page only; scope `openid` only; one user flow, sign-up opened with `prompt=create` (ADR 0052); setup in runbook `customer-sign-in.md` | Client |
| CQ-4 (Q29) | Check-in advice wording on "What happens next". Should next steps show a support phone or WhatsApp line? Should nationality default to Tunisia? (C3) | Generic airline check-in advice (usually online 24 to 48 hours before departure; the airline's rules apply) and a link to `/help`; no phone or WhatsApp line; nationality not preselected | Product owner |
| CQ-5 (Q30) | The travel documents (PDF): the issuer's legal name, address, licence number, IATA code, phone and email; the legal footer; is an IATA Resolution 722 receipt needed; should the hotel voucher show a price? (C5) | No values invented: the Api and Worker **do not start outside Development** until `Orders:TripDocuments:Issuer` has a legal name, address and email; no legal footer; an itinerary, not a 722 receipt; no price on the voucher | Product owner, Counsel |
| CQ-6 (Q31) | How often may a customer have their documents emailed again? (C5) | 3 times per order in 24 hours | Product owner |
| CQ-7 (Q32) | The booking site's public domain, for search engines (depends on Q2). (C6) | None: until `PUBLIC_ORIGIN` is set, `robots.txt` keeps every crawler out | Product owner |
| CQ-8 (Q33) | Promo codes: who proposes and who approves; is a budget limit in money needed besides the limit on uses; may a code combine with another offer; is the discount shown on the travel documents? (C7) | Commercial proposes, Finance approves (ADR 0054); uses are limited, money is not; one code per order, once per customer unless stated; shown on the itinerary PDF | Product owner |
| CQ-9 (Q34) | The booking form asks every flight traveller for a passport. Should it be stored even when the airline does not require it? | Asked for always; sent and stored only when the airline requires it (ADR 0020) | Product owner, Counsel |
| CQ-10 (Q35) | Customers can now give a company name, tax (GST) number, address and state. Do we have to issue an official tax invoice, and for which country? | The details are printed on the payment receipt, and the page says it is not an official GST invoice (ADR 0057) | Product owner, Accountant |
| CQ-11 | The names and contents of the three fares (Saver, Flexi, Refundable Plus), and the fees shown, are invented for testing until the real airline supplier is connected. Which fares should we sell then? | Whatever the supplier returns is shown; nothing is added (ADR 0056) | Product owner |
| CQ-12 (Q38) | Selling add-ons: our margin on seats, meals and bags; the refund rules; what we do when a flight is booked but an extra is refused; which insurer, and our right to sell its policy | The Add-ons step shows and prices them, but never books or charges them; not for go-live before this is answered | Product owner |
| CQ-13 (Q39) | Should customers have a wallet? It holds their money, so: is that allowed in Tunisia without a licence, which gateway fills it, do refunds go there, does it expire? May we offer to save a card? | Example amounts in development only; in production the page says the wallet is not open, and no card is saved (ADR 0062) | Product owner, Counsel |
| CQ-14 (Q40) | When a customer asks us to delete their account: how many days do we have, who does it, and what must we keep? | Recorded and logged, never automatic; the customer can withdraw (ADR 0062) | Product owner, Counsel |

## 5. Defaults Claude decided under delegated authority, for the business to confirm

These are working and recorded in their ADRs. The business can keep them or change them:
- Decided by the product owner: no sale under 4 hours before departure, a return at least 2 hours after the outbound lands (Q36), and expired selections deleted after 7 days (Q37).
- Hotels are not in the launch scope; flights come first (Q1, Q3).
- Combined flight and hotel orders are not at launch (Q7).
- Group bookings (10 or more passengers) and child-only bookings are refused online and sent to support (Q13).
- A supplier booking that is not as agreed goes to staff review; staff decide within the payment-hold deadline (Q15, ADR 0025).
- Releasing a legal hold needs a second approver, and a 30-day grace period applies before the purge (Q16, ADR 0026).
- Customers ask to cancel and see an indicative refund quote; staff complete every cancellation (Q22).
- The itinerary and e-ticket email are English HTML, labelled "Itinerary", with the same content as a PDF (Q23, Q30, ADR 0053).
- A booking found after the payment hold was released is cancelled at the supplier and never charged (Q24, ADR 0040).
- The legal pages are draft shells with no legal wording, kept out of search engines; no terms checkbox and no cookie banner until counsel answers (Q25).
- Customer account data is kept until the customer deletes it; marketing email is off until an explicit opt-in against a versioned draft wording; up to 9 saved travellers, never with documents (Q26, Q27, ADR 0051).
- Replaying an undelivered system message needs the `outbox.replay` permission and a ticket reference, with no second approver (ADR 0040).
