# 0037. Staff flight cancellation at the supplier, `CancellationPending`, and the refund quote

- **Status:** Accepted (2026-12-23). Claude makes architecture defaults and records them here (product owner's standing decision, 2026-12-22). The product owner reviews it with batch 1b's PR.
- **Date:** 2026-12-23
- **Deciders:** Product owner; engineering lead
- **Related:**
  - [0027](0027-refunds-and-cancellations.md): §2 is partly superseded, for flights.
  - [0036](0036-flight-ticketing-and-capture-on-ticket-issue.md): its "supplier cancellation is not a state" row is partly superseded, for staff cancellations.
  - [0015](0015-synchronous-cross-module-commands-for-checkout.md): amended, see §4.
  - [0032](0032-shared-mock-payment-state.md), [0029](0029-customer-trips-and-cancellation-requests.md), [0004](0004-supplier-provider-abstraction.md).
  - Failure scenarios F-40 to F-42 and F-46 to F-49. Backlog FLT-04 and CUS-18.

## Context
Under ADR 0027, staff cancel a booking at the supplier's desk and then record it: they type in the desk reference and the supplier's refund. Since ADR 0036, the flight port can cancel a booking itself (`CancelBookingAsync`, whose answer is void, refund or plain cancellation), and the Worker already uses it for a failed ticketing.

Leaving the staff flow on desk records would bring these problems:
- a typed refund that nobody checked against the supplier;
- no handling of a lost answer;
- no way to show staff (and later the customer, CUS-18) the refund before the cancellation is sent.

## Decision

### 1. Staff cancel a flight through its supplier
A Cancellation case for a flight item sends the cancellation to the supplier, not a desk record. Hotels keep the desk record of ADR 0027 until a hotel supplier can cancel.

- **Payment state is checked before anything is sent:**
  - Never charged (flights are charged on ticket issue): the case ends `NoRefund`, and the hold is released once the cancellation settles. No "nothing was booked" message is published.
  - Charged with a refundable balance: the case holds `paid − fee`. If that exceeds what can still be refunded, the request is refused before any send.
  - No balance but a charge still in progress: 409 `capture-in-progress`.
  - The charge failed: the cancellation goes ahead with `NoRefund`.
- **Save before the call:** the item becomes `CancellationPending` and the case `AwaitingSupplier`, in one save. Only then is the supplier called, once, and the answer applied in a second save. That save retries from a fresh load on a concurrency conflict.
- **A typed refund is refused** for a flight (400 `supplier-refund-not-accepted`). A desk record is allowed for a flight only after its supplier refused.

### 2. The refund follows what the supplier states
- `BookingCancelled`: the supplier charged nothing, so the basis is what was paid.
- `TicketsVoided` or `TicketsRefunded`: the basis is the supplier's stated refund, in the order's currency only.
- The refund is `min(basis, paid) − fee`, never above what the case holds. It then waits for a second person's approval, as in ADR 0027.
- **No amount stated** (or one in another currency): the item is `Cancelled`, and the case stays `AwaitingSupplier` with the `SupplierRefundNotStated` alert.
  - Staff record the supplier's statement through `POST /api/admin/v1/refund-cases/{caseId}/supplier-refund`. That endpoint is idempotent by key, audited, and needs `refunds.request`.
  - Whoever records the statement cannot approve the refund.
- **Refused:**
  - A ticketed flight reverts to `Fulfilled` (or `Confirmed`) with `SupplierCancelOutcome = Refused`, and the system closes the case as `Rejected`. Staff may then record a cancellation agreed at the supplier's desk.
  - An unticketed booking is `Cancelled`: it lapses at its deadline at no cost.

### 3. `CancellationPending` is a state
- **It moves to:**
  - `Cancelled`, when the supplier confirms;
  - its from-state (`Fulfilled` or `Confirmed`), when the supplier refuses.
- **Customer and order status:** `CancellationPending` shows as the state it came from. That is `PendingConfirmation` (shown as "being ticketed") if never ticketed, and `Confirmed` otherwise.
- **Unknown answer:** the Worker job `orders.watch-ticketing` looks the booking up by our reference after 5 minutes:
  - Cancelled → settled.
  - Still active → sent again, after saving the attempt first. A supplier cancel by our reference on an active booking is safe, and it voids late tickets. Tickets found on a never-ticketed flight raise `TicketIssuedAfterCancelRequest` once (recorded as `LateTicketsSeenAt`). A refusal after that never lets the booking "lapse": the item stays `CancellationPending`, escalated, still looked up, and the hold is not released.
  - Not found, for a never-ticketed flight, after 15 minutes → `Cancelled`.
  - Resends and other unsettled lookups back off (30 s doubling, at least 5 minutes between sends, at most 30 minutes). After 24 hours it raises `SupplierCancelUnresolved` once.
- A late answer uses the fee stored on the case when it was opened, never the current configuration.
- The quote applies the same payment checks as opening the case: 409 `capture-in-progress` while the charge is being taken, and 409 `exceeds-refundable` when other refunds hold the balance.
- Only the person who opened a case may withdraw it. Whoever recorded the supplier's refund also cannot approve it.
- **The customer** is told `OrderCancellationRecorded` when the supplier confirms. A customer request (ADR 0029) is completed at the same point.
- Settlement of the payment waits while any item is `CancellationPending`.

### 4. Amendment to ADR 0015: an inline supplier call from a staff request
- ADR 0015 allows synchronous cross-module commands only in checkout. This decision adds one more: the staff cancellation calls `IFlightBookings.CancelAsync` inline, with `CancellationToken.None`, after the first save.
- **Why:** the mock flight supplier keeps its bookings per process. A cancel sent from the Worker would not find a booking the Api made.
- **What keeps it safe:** the call is idempotent by our reference, the state is saved before the call, and an unknown answer is looked up, never resent blindly.
- This is revisited once the mock flight state is shared, as ADR 0032 did for payments. The cancellation can then move to the outbox and the Worker.

### 5. The refund quote is a read
- `GET /api/admin/v1/orders/{orderId}/refund-quote?itemId=` returns what a cancellation would refund now, and changes nothing. It needs `refunds.request` and is rate-limited like supplier calls.
- **For a flight:** the quote is the supplier's own (a new read-only port operation, `QuoteCancellationAsync`, gated by `ProviderOperation.QuoteCancellation`). If the supplier is unreachable, the answer is 503 `quote-unavailable`.
- **For a hotel:** the quote is computed from the agreed terms ("at least").
- **For a never-charged order:** 0.
- The customer-facing quote reuses this query when self-service cancellation comes (CUS-18).

### 6. The mock supplier
- An unticketed booking → `BookingCancelled`, with no refund stated.
- Ticketed the same UTC day → `TicketsVoided`, refunding the full price.
- Ticketed on a later day → `TicketsRefunded`, at 80% of the price (rounded to 3 decimals, banker's rounding).
- Two new surname scenarios: `SCENARIO-CANCEL-REFUSED` and `SCENARIO-CANCEL-REFUND-UNSTATED`.

## Consequences
- The schema gains:
  - on items: `CancellationRequestedAt`, `SupplierCancellationKind`, `SupplierRefundAmount`, `CancellationEscalatedAt` and `LateTicketsSeenAt`;
  - on refund cases: `ReadyAt` (the approval window starts once the refund is known) and the statement columns.
- Migration: `AddStaffFlightCancellation` (orders).
- admin-web gains:
  - a "Cancelling at the supplier" queue;
  - the quote button;
  - an awaiting-supplier state with the statement form.
- New alerts: `SupplierCancellationRefused`, `SupplierRefundNotStated`, `TicketIssuedAfterCancelRequest` and `SupplierCancellationWithoutCase`. `SupplierCancelUnresolved` now also covers staff cancellations.
- What a supplier is "sellable" with is unchanged. A supplier that cannot cancel still sells, and staff use the desk path after a refusal.
- Not covered: multi-item partial flight cancellations (an order holds one flight item today), and the customer self-service cancellation.
