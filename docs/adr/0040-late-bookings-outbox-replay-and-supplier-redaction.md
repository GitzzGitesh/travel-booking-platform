# 0040. Bookings found after release, outbox dead-letter replay, and supplier traffic redaction

- **Status:** Accepted (2026-12-27). Claude makes architecture defaults and records them here (product owner's standing decision, 2026-12-22). The product owner reviews it with batch 5's PR.
- **Date:** 2026-12-27
- **Deciders:** Product owner; engineering lead (delegated authority)
- **Related:**
  - [0025](0025-booking-review-resolution-and-payment-hold-deadlines.md) and [0037](0037-staff-flight-cancellation-at-the-supplier-and-refund-quote.md) (both extended here, not superseded), [0021](0021-booking-orchestration-supplier-booking-and-capture.md), [0022](0022-staff-access-module-and-audit-log.md), [0007](0007-async-processing-worker-and-outbox.md), [0004](0004-supplier-provider-abstraction.md).
  - Failure scenarios F-28, F-80 and F-81; F-24 and F-25 notes. Backlog ADM-17, ADM-18 and FLT-07. Open question Q24, with the default below.

## Context

Three gaps were left in operations:

- **A supplier booking found after the item was concluded not booked.** Reconciliation concludes "not booked" only after `NotFoundConclusiveAfter`, then the item is `Failed` and the payment hold is released (ADR 0021). Rarely, a later lookup or a late answer still finds a booking. Until now this was only logged (`LogBookingFoundAfterFailure`): `Failed` is terminal, so nobody was asked to act and the supplier booking stayed live. It cannot be charged: the hold is gone, there is no off-session (merchant-initiated) charge, card entry needs the customer, and no gateway is chosen (PAY-01).
- **Outbox messages given up after 10 attempts.** `OutboxDispatcher` stops at `MaxAttempts` and sets `FailedAt`. Nothing listed them, and the only recovery was a hand-written SQL update. The outbox is per module: `orders.OutboxMessages` and `payments.OutboxMessages`.
- **Supplier traffic in logs.** Supplier error bodies (Amadeus travelers, Duffel passengers, Stripe `billing_details`) could reach `ProviderError.Message`, the timeline and logs, and the default `HttpClient` logging wrote supplier URIs. `provider-integration.md` required a redaction layer that did not exist.

## Decision

1. **A booking found after release goes back to review.** This is the only exit from `Failed`.
   - `Order.FoundBookedAfterFailure` moves a `Failed` item to `ManualReview`, records the supplier booking (`provider:locator` on the timeline) and any tickets, and sets `OrderItem.BookedAfterReleaseAt`. A repeat with the same booking is a no-op; another booking is a conflict; any other from-state is illegal. No new status value.
   - It is never charged or ticketed. An uncharged late booking (the order's settlement was already requested) counts as `Failed` for the order, so the customer keeps "not booked, not charged". With the hold still held it counts as `ManualReview`, which blocks settlement until a person decides.
   - Staff see it in the "Booked after release" queue (`GET /api/admin/v1/orders?itemStatus=BookedAfterRelease`) with the `BookingFoundAfterFailure` alert.
   - **Flights are cancelled through the supplier** (`POST /api/admin/v1/orders/{orderId}/items/{itemId}/supplier-cancellations`, `bookings.review.resolve`). The item is saved `CancellationPending` and audited before anything is sent, and the existing ADR 0037 `FlightCancellations` path sends it with no refund case. Only the request that saved sends; a repeat is 409 with where the item stands. A lost answer is looked up by our reference by the Worker. Once cancelled, the timeline says "never charged; no refund due" and no customer notice is sent.
   - A refusal returns a ticketed late booking to review, where staff record a desk cancellation (ADR 0025); an unticketed one lapses to `Cancelled` (ADR 0037). A desk record for a late flight is refused (409 `supplier-cancel-first`) until the supplier refused. Hotels have no supplier cancel (`IHotelBookings`), so they keep the ADR 0025 desk record.
   - **Accept as booked** is allowed only while the hold is still held, and charges the agreed price. Once the hold was released it is refused (409 `hold-released`), and a staff review check never confirms it.
   - **Q24 default:** always cancel at the supplier, as ADR 0025 §4 already sets for a booking we cannot charge. Re-authorizing (asking the customer to pay again) is not built.
2. **Outbox dead letters are listed and replayed per module.**
   - One BuildingBlocks service, `OutboxDeadLetters<TContext>` behind `IOutboxDeadLetters`, registered keyed per module (`orders`, `payments`). Each module maps thin endpoints over its own schema: `GET /api/admin/v1/outbox/{module}/dead-letters` and `POST .../dead-letters/{messageId}/replay`. No cross-schema access.
   - The list returns the type, times, attempts, last error, correlation id and order id, never the payload.
   - A replay is one conditional update (`FailedAt IS NOT NULL AND ProcessedAt IS NULL`) that clears `FailedAt`, resets the attempts and keeps `LastError`, with its audit row (`outbox.replay`) in the same transaction. So a dead letter is replayed exactly once; a second replay is 409 `not-dead-lettered`.
   - Safety rests on existing guarantees: every handler is inbox-deduplicated or protected by a unique constraint, and a capture request is state-checked by Payments and executed with our idempotency key. A message consumed but never marked processed becomes a no-op.
   - **Permissions:** `outbox.read` and `outbox.replay`, held by Operations (and Administrator through all permissions), not by Finance. **No maker-checker:** a replay re-delivers a decision the system already committed and creates no new financial intent. It needs the permission, a ticket reference and an audit row.
3. **Supplier free text reaches logs only redacted.**
   - `SupplierHttp`, which builds every `ProviderError.Message`, passes the failure description through `SupplierRedaction.Redact`: JSON values under personal or card keys become `[redacted]`, then emails, card-like digit runs, phone numbers and ISO dates are masked, and the text is clipped.
   - Free-text log parameters in Integrations are a `RedactedText`, made only by `SupplierRedaction.Redact` or `SupplierRedaction.Code`.
   - Supplier `HttpClient`s call `RemoveAllLoggers()`, so the factory's URI and header logs are gone.
   - Architecture tests fail the build on untyped `LoggerExtensions` calls in Integrations and on free-text string parameters of supplier log methods.
   - A supplier-call capture store is not built (its retention is undecided); this only makes capture impossible without redaction.

## Consequences

**Positive**
- A late booking always ends in exactly one of: Cancelled, Failed with a desk reference, or Confirmed with the hold intact. It is never captured after release and never disappears unresolved.
- A given-up message is recovered by staff, once and audited, without SQL.
- Personal and card data in supplier traffic cannot reach logs, errors or the timeline, and new code cannot bypass that without failing the build.

**Negative / trade-offs**
- A late booking whose hold was released is always cancelled, even when the customer might have paid again (Q24).
- If every save of the late outcome loses, the outcome is only logged (`LogOutcomeNotSaved`, a Warning), because a `Failed` item is not reconciled again. This is as rare as before; the runbook covers it.
- Redaction is a deny list: a new supplier field name with personal data needs adding. The value patterns catch the common shapes.

**Follow-ups**
- Q24 (re-payment for a late booking), once a gateway with off-session charges is chosen.
- A supplier-call capture store, with its retention.
- Bulk replay; dead letters of Payments webhook processing (not the outbox); a supplier cancel for hotels.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| A new `BookedAfterRelease` item status | More states and CHECK constraint changes; `ManualReview` plus a timestamp reuses ADR 0025's and ADR 0037's machinery unchanged |
| Re-authorize the payment for a late booking | No off-session charge exists, card entry needs the customer, and the gateway is undecided (PAY-01): Q24 |
| Cancel a late booking at the supplier automatically | A ticketed booking may need a person (voiding, refusals); one audited staff action keeps a human in the loop for a rare case |
| One cross-module outbox endpoint | It would read another module's schema; each module keeps its own |
| Maker-checker for replay | A replay creates no new financial intent; handlers are idempotent; the permission and audit are enough |
| Redact at the logger (a logging filter) | Too late: `ProviderError.Message` reaches the timeline and problem responses before any log |
