# 0053. Trip documents: the PDF, the email attachment and the customer's resend

- **Status:** Accepted (2027-01-01, Claude, delegated: the customer-site plan's defaults). The issuer's details and the legal footer wait for the client (Q30, CQ-5); the resend limit for the product owner (Q31, CQ-6).
- **Date:** 2027-01-01
- **Deciders:** Product owner (delegated defaults, customer-site plan approved for delivery)
- **Related:**
  - [0024](0024-notifications-module-and-email-delivery.md) (notices), [0020](0020-traveller-personal-data-store-and-retention.md) (traveller data), [0036](0036-flight-ticketing-and-capture-on-ticket-issue.md) (ticketed before confirmed), [0038](0038-pricing-module-markup-and-service-fee-rules.md) (what a customer sees of a price), [0015](0015-synchronous-cross-module-commands-for-checkout.md).
  - `docs/product/customer-site-plan.md` chunk C5; backlog CUS-15, CUS-16, NTF-03; failure scenarios F-138 to F-143; runbook `customer-notices-and-hold-deadlines.md`.

## Context

A customer could print an HTML itinerary, but not save or receive a document: no PDF, no email attachment, and no way to have the confirmation sent again. A hotel expects a voucher.

## Decision

1. **One PDF per order, one page per confirmed booking:** an "E-ticket itinerary" for a ticketed flight, a "Hotel voucher" for a stay. Only bookings that stand now (chargeable, not being cancelled, not found after the hold was released, ADR 0040).
2. **Orders owns it.** `Modules.Orders` reads the flights and stays through the existing query contracts, and the names through a new, narrow Customers contract `IOrderTravellerNames` (names and passenger types only). `ITripDocumentRenderer` is the port; `Infrastructure/Documents` is the only code that knows the PDF library (architecture tests).
3. **Rendered on demand, never stored.** No blob storage and no table: the file always says what is booked now, and there is no second copy of personal data to purge.
4. **Library: `PDFsharp-MigraDoc`, pinned to exactly 6.2.4.** It is the last release under the **MIT** licence. **6.5.0 and later are AGPL-3.0-only**, which a closed-source service cannot use without publishing its source. Dependabot ignores 6.5 and later; nobody raises the pin without a new ADR. If 6.2.x ever needs a security fix it will not get, replace the library behind the port. The font is Figtree (SIL OFL 1.1, licence embedded), so output does not depend on the host's fonts.
5. **Content.** Names, reference, ticket numbers, flights in local times with their zones, and the fare, service fee and total for a flight. **A voucher never shows a price**, not even the cancellation charge, because the traveller hands it to the property. Never a birth date, gender, contact or document number. No name or reference in the file name or the PDF's properties. The note says the airline's e-ticket record is the authoritative one (Q23): this is not an IATA Resolution 722 receipt.
6. **Issuer.** `Orders:TripDocuments:Issuer` (legal name, address, email; optionally phone, licence, IATA code) is printed on every page. Both hosts refuse to start without it outside Development. The real values are not invented (Q30).
7. **Download:** `GET /api/v1/orders/{orderId}/trip-document`, customer policy, owner-checked, `no-store, private`, `nosniff`, 20 per 10 minutes per customer (each one costs CPU). 409 `no-documents` or `documents-unavailable`.
8. **Resend:** `POST /api/v1/orders/{orderId}/trip-document-resends` with an idempotency key; 202. At most 3 per order in 24 hours, 429 `resend-limit-reached`. The request row and the event `orders.TripDocumentsResendRequested` are one save. Two unique indexes enforce it: customer and key, and order and **sequence number**, so parallel requests with different keys cannot pass the limit. It goes only to the contact on the order, read when it is sent. It is not a state change, so it adds no timeline entry.
9. **Email.** The confirmation, the partial confirmation and the resent notice (`trip-documents-resent`) carry the PDF, rendered in the Worker when they are sent. **A notice is never held back for it:** if it cannot be rendered or is over 5 MB, the email says where to download it and the alert `TripDocumentUnavailable` is logged (F-138).

## Consequences

**Positive**
- The customer can save, print and receive the documents. Staff resend (BO-6) can reuse the event (`RequestedBy = Staff`).
- No new project, host, storage or cloud service.

**Negative / trade-offs**
- A dependency frozen at a version that gets no new features, and possibly no fixes. It renders our own text only, never a customer's file.
- The attachment puts names and references in the customer's mailbox. The email already carried the reference; the names are new.
- A slow render holds the Worker's notice loop for that email (about 20 KB and a fraction of a second today).

## Alternatives considered

| Option | Why not chosen |
|---|---|
| PDFsharp 6.5 or later | AGPL-3.0-only |
| QuestPDF | Its free licence depends on the company's yearly revenue: a commercial condition to track |
| iText | AGPL or a paid licence |
| A headless browser printing the itinerary page | A browser in the Worker: a large image, memory and attack surface |
| Storing the PDF in blob storage | A second copy of personal data to secure and purge, and it goes stale |
| A per-address rate limit for downloads | The limiter runs before authentication, so customers behind one address would share it |
