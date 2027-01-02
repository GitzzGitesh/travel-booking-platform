# Booking lifecycle

**Status:** ADR 0005 is accepted for flights. States are refined during Phase 3 and must stay in sync with code and tests (`Modules.Orders`, from Phase 3 chunk 1).

## Checkout orchestration (happy path)

```mermaid
sequenceDiagram
  autonumber
  participant C as Customer (web)
  participant API as Api (Orders)
  participant P as Payments
  participant S as Supplier (via port)
  participant W as Worker
  C->>API: POST /orders (offerId, travellers, Idempotency-Key)
  API->>S: Revalidate offer (price/availability)
  S-->>API: Price confirmed (or changed → 422 price-changed)
  API->>P: Create PaymentIntent (manual capture, key = paymentId: one per payment attempt)
  P-->>C: client_secret → Stripe Elements (SCA if required)
  C->>API: POST /orders/{id}/confirm (Idempotency-Key)
  API->>P: Verify authorization succeeded
  API->>S: Book (client reference = orderItemId)
  S-->>API: Confirmed (provider ref, locator), unticketed
  API->>S: Issue tickets (same reference, agreed total; ADR 0036)
  S-->>API: Ticket numbers
  API->>W: Outbox (same save): capture the ticketed flights, customer notice
  API-->>C: 200 Confirmed
  W->>P: Capture (key = paymentId:capture)
```

When the supplier write outcome is unknown (timeout or ambiguous 5xx), the API responds `202 Accepted` with the order in `PendingConfirmation`. The Worker reconciles.

**As built (Phase 3 chunk 3), up to `Booking`, with no endpoint:** `AuthorizeCheckoutHandler` (Orders) takes the signed-in customer's own order (Q8), and only while it awaits payment.
0. If an attempt was already made with this payment key, it is finished first (`IOrderPayments.ResumeAsync`: a lookup, never a second authorization), whatever the supplier says now. After a timeout the funds may be held, and only this lookup finds them.
1. Otherwise it revalidates every item with the supplier through `IFlightSelections.RevalidateAsync`. A changed price, an expired or sold-out offer, an offer with under two minutes left, or a flight we may no longer sell (`BookingWindow`: under 4 hours to departure, or a return under 2 hours after the outbound lands; F-160, F-161) stops the checkout with nothing authorized. Search, selection, price checks and order creation apply the same rule. A payment attempt resumed in step 0 is not checked again: its booking can only follow within the offer's own expiry, which bounds how late it can be.
2. `Order.RefreshOffer` adopts the fresh expiry. It adopts a new price only with a newly accepted quote (F-01), and records that on the timeline.
3. It authorizes the server-side order total through `IOrderPayments`.
4. Only an authorized payment of exactly the order's total moves the order to `Booking` (`StartBooking` with the payment attempt id). A decline, a challenge, an unknown outcome or a manual review leaves the order `AwaitingPayment`. An authorization the order will not book on (a different amount, or the offer expired meanwhile) is noted once on the timeline, with its reference, as a hold to release (`AuthorizedButNotBookable`); the release itself comes with the void step.

5. **As built (booking orchestration, ADR 0021):** the request that saved the move to `Booking` books every item with its supplier through `IFlightBookings`, with the travellers read for this booking only, under the item id as our client reference.
   - Booked → `Confirmed`, with the locator (PNR) and ticketing state.
   - NotBooked → `Failed`.
   - Unknown → `PendingConfirmation`.
   - Mismatch → `ManualReview`.

   Once no item is unsettled, the payment is charged for the chargeable items, or released if none is, through the outbox in the same save.

6. **As built (ticketing, ADR 0036):** a booked flight is `Confirmed` with its PNR, unticketed, and is not chargeable yet. The same request then asks for its tickets (`FlightTicketing`):
   - `Ticketing` is saved first, so only that request sends.
   - Issued → `Fulfilled`, now chargeable.
   - Definitely not issued → `FulfilmentFailed`: never charged, and its booking is cancelled at the supplier by the Worker.
   - Unknown → stays `Ticketing`, looked up by the Worker and never asked again.

   Chargeable items are `Fulfilled` flights and `Confirmed` hotels. A flight confirmed already ticketed before ADR 0036 also counts. The customer sees `PendingConfirmation` while tickets are awaited, `Confirmed` once issued, and `Failed` if not. `POST /api/v1/orders/{id}/checkout` (Idempotency-Key, the provider's payment token) answers 200 (Booked, BookingFailed, Declined, ActionRequired) or 202 (BookingPending, PaymentPending: poll `GET /orders/{id}`). A repeat of the same key returns where the booking stands, never a second hold or booking.

## Pricing points and net versus customer price (ADR 0038)
- **Where prices are set:** search, selection and every revalidation (including checkout's) price the supplier's offer with the current pricing rules (`ICustomerPricing`, Pricing module): one rule per offer, never stacked; no rule in the offer's currency means zero charges, never an FX conversion (F-07). If the rules cannot be read, these steps fail closed with 503 `try-again`, never with zero charges (F-06).
- **What is stored:** the selection keeps its charges (markup, service fee, per-passenger markups, rule id and version). The order item keeps `SupplierPrice` (net), `Markup`, `ServiceFee` and the rule reference, and `AgreedPrice` = supplier + markup + fee is the customer total (domain invariant plus the `CK_FlightOrderItems_PriceBreakdown` CHECK). Creation and repricing timeline entries record the composition (staff only).
- **A change mid-journey:** a revalidation is `Confirmed` only when the supplier price and the markup and fee amounts are all unchanged. A rule approved between selection and payment gives `PriceChanged` at checkout with previous/new totals and fees, nothing is authorized, and the customer accepts and retries (F-05). An authorized order is never repriced.
- **Suppliers see the net price only:** booking, ticketing (`MaximumTotalPrice`), cancellation lookups and every reconciliation send and check `SupplierPrice`, never `AgreedPrice` (F-08). Payment, capture and refunds use the customer total (see the payment lifecycle).
- **Refunds:** `OrderItem.CustomerRefundFor`: the supplier refund (capped at the net price), plus the same share of the markup, plus the service fee when `Refunds:RefundServiceFee` is true (the default), less the cancellation fee; floor 0, cap the agreed price (F-09). With zero charges this equals the ADR 0027 formula.
- **Promo codes (ADR 0054):** while the order awaits payment and no payment attempt is live, its customer may apply or remove one code (`PUT`/`DELETE …/promo-code`). Pricing computes the discount on the total before it and holds one use per order; the item keeps `Discount`, so `AgreedPrice` = supplier + markup + fee − discount, above zero, and both changes are on the timeline. Checkout asks Pricing again every time: if the total is no longer the one the order showed, it is saved and the answer is 422 `promo-discount-changed`, with nothing authorized (F-149). The Worker redeems the use of a booked order and gives back the others. A refund is reduced by the discount's share (F-151).

## Order item (booking) state machine

```mermaid
stateDiagram-v2
  [*] --> Draft
  Draft --> PriceChanged: revalidation price differs
  PriceChanged --> Draft: customer accepts new price
  Draft --> Expired: offer expired
  Draft --> AwaitingPayment: revalidated
  AwaitingPayment --> Booking: payment authorized
  AwaitingPayment --> Abandoned: offer expired / checkout given up (no authorization outstanding)
  Booking --> Confirmed: supplier confirmed
  Booking --> Failed: supplier definitively rejected
  Booking --> PendingConfirmation: timeout / unknown result
  PendingConfirmation --> Confirmed: reconciliation finds booking
  PendingConfirmation --> Failed: reconciliation confirms no booking
  PendingConfirmation --> ManualReview: unresolved after limit
  ManualReview --> Confirmed
  ManualReview --> Failed
  Confirmed --> Ticketing: flight tickets requested (saved before the call)
  Confirmed --> Fulfilled: flight booked already ticketed
  Ticketing --> Fulfilled: tickets issued (call or lookup), then charged
  Ticketing --> FulfilmentFailed: definitely not issued (refusal, or unticketed after 15 min)
  FulfilmentFailed --> [*]: never charged; released once its booking is cancelled at the supplier (timeline notes)
  Fulfilled --> CancellationPending: staff cancel a flight (saved before the call, ADR 0037)
  Confirmed --> CancellationPending: staff cancel a flight (saved before the call, ADR 0037)
  CancellationPending --> Cancelled: supplier confirmed (answer or lookup)
  CancellationPending --> Fulfilled: supplier refused (ticketed)
  CancellationPending --> Confirmed: supplier refused (an item from before ADR 0036, which needs no tickets)
  Confirmed --> Cancelled: hotel desk record, or a flight after its supplier refused (ADR 0027)
  Failed --> ManualReview: supplier booking found after it was concluded not booked (ADR 0040)
  ManualReview --> CancellationPending: staff cancel a late flight at the supplier (ADR 0040)
  CancellationPending --> ManualReview: supplier refused a ticketed late flight (ADR 0040)
  Cancelled --> [*]
  Failed --> [*]
```

Notes:
- **As built (Phase 3 chunk 1):** an order item is created only from a Flights selection that is already revalidated and `Confirmed` (chunk 5), so `Draft` is transient (`Draft → AwaitingPayment` at creation). `Draft → PriceChanged` and `Draft → Expired` are handled before ordering by the selection's own state machine. An offer expiring while awaiting payment is `AwaitingPayment → Abandoned` (and booking is refused once it has expired). A card decline leaves the item `AwaitingPayment` for another attempt (F-20). An authorization with an unknown outcome is resolved on the payment side and never becomes `Abandoned` while a hold may exist. The payment authorization belongs to the order: `StartBooking` moves all items to `Booking` together, and every timeline entry carries its provider reference. A booking that exists but not as agreed (a supplier `Mismatch`, chunk 6) is `Booking → ManualReview`.
- `SupplierChanged` (schedule change or hotel walk) will be added as a flag/sub-state on `Confirmed`/`Fulfilled` when involuntary changes are implemented.
- The **Order status is derived** from its items: all confirmed → `Confirmed`; mixed → `PartiallyConfirmed`; any pending → `Pending`; all failed → `Failed`. For this, a flight awaiting or in ticketing counts as pending, `Fulfilled` as confirmed, and `FulfilmentFailed` as failed (ADR 0036).
- **As built (ADR 0036):** `Ticketing`, `Fulfilled` and `FulfilmentFailed` are flight-only. A hotel stays `Confirmed`. Supplier cancellation of a failed item is a set of timeline notes, not a state: `SupplierCancelStartedAt`, then `SupplierCancelSettledAt` with `SupplierCancelOutcome` (`Cancelled`, `Refused` or `Unresolved`). The hold is released only once it has settled. A flight awaits tickets until it has ticket numbers; only items with `TicketsRequired` (flights ordered since ADR 0036) wait, so older orders keep their meaning. The agreed price is the ticketing ceiling (`MaximumTotalPrice`).
- **As built (ADR 0037):** a staff cancellation of a flight is the state `CancellationPending`, with its refund case `AwaitingSupplier`. The supplier's answer sets `SupplierCancellationKind` and `SupplierRefundAmount` and makes the case `PendingApproval` (or `NoRefund`). A refusal reverts the item and closes the case `Rejected`; a never-ticketed flight is `Cancelled` (it lapses), unless the supplier showed tickets for it after the request, when it stays `CancellationPending`, escalated, with the hold kept. Customers and the order status see the from-state. Payment settlement waits while any item is `CancellationPending`.
- **As built (ADR 0040): booked after release.** `Failed` is terminal except for one exit: when a later lookup or answer finds a supplier booking for a `Failed` item, `Order.FoundBookedAfterFailure` moves it to `ManualReview`, records the booking (`provider:locator`) and any tickets, and sets `BookedAfterReleaseAt`. A repeat with the same booking is a no-op; another booking is a conflict.
  - It is never charged or ticketed. Once the order's settlement was requested (the hold released), the item counts as `Failed` for the order status in every later state, so the customer still reads "not booked, not charged". While the hold is still held it counts as `ManualReview`, which blocks settlement.
  - Staff see it in the "Booked after release" queue. A flight is cancelled through the supplier from review (`ManualReview → CancellationPending`, saved and audited before the call, no refund case); the Worker's lookup settles it, and the timeline notes "never charged; no refund due". A refusal returns a ticketed one to review for a desk record; an unticketed one lapses to `Cancelled` (the timeline says the supplier refused and the booking lapses at its ticketing deadline, never that it was cancelled). A hotel keeps the desk record.
  - Accept as booked is allowed only while the hold is held (otherwise `hold-released`), and clears `BookedAfterReleaseAt`. A desk record for a late flight needs the supplier's refusal first (`supplier-cancel-first`). Re-authorizing is not built (Q24).
- **What the customer sees (batch 4, CUS-16, CUS-18, CUS-19):** read-only views, with no new state or transition.
  - **Ticket numbers:** `ticketNumbers` on an order item come from `OrderItem.IssuedTicketNumbers`. They are filled only for a `Fulfilled` flight, or a `CancellationPending` one that has tickets, and are empty for cancelled or failed items and for hotels. Staff still see every recorded ticket number.
  - **E-ticket confirmation:** `OrderBookingSettled` carries each flight's ticket numbers. Since ADR 0036 it is published only after ticketing, so the booking confirmation is the e-ticket email (template version 2, with the flights in local times and their zones).
  - **Printable itinerary:** `/booking/:orderId/itinerary` in customer-web, built from the same two owner-checked endpoints as the booking page (the order and the travellers' names).
  - **Travel documents (ADR 0053):** `GET …/trip-document` renders one PDF page per booking that stands now (ticketed flights, confirmed stays), on demand and never stored; the confirmation email carries it. `POST …/trip-document-resends` emails it again (3 per order in 24 hours). Neither changes any state, so neither is on the timeline.
  - **Cancellation quote:** `GET /api/v1/orders/{orderId}/cancellation-quote` runs `RefundQuoteQuery` (ADR 0037) for each cancellable item of the customer's own order. It reduces each result to what was paid, the refund, our fee and a basis (NothingCharged, HotelTerms, SupplierQuote, KnownAfterCancellation, Unavailable), and gives a total only when every refund is known in one currency. It is indicative, never stored, and never an input to the cancellation: staff still cancel, and the refund is computed again then. It has the `SupplierCalls` rate limit; every item unavailable is 503 `try-again`; a failed quote never blocks the request to cancel (ADR 0029).
  - **Refund status:** `refunds` on `GET /api/v1/orders/{id}` maps each refund case to Processing (AwaitingSupplier, PendingApproval, Approved), Refunded, Delayed (RefundFailed) or NoRefund. A Rejected case is left out. The amount is shown only once approved (0 for NoRefund). The reason, the people, the fee and the supplier's refund are never shown (F-68).

## Invariants
1. Only aggregate methods change state. Every change appends to the **timeline** (actor, timestamp, from→to, reason, correlation ID, provider reference).
2. `Booking → Failed` only on a **definitive** supplier rejection. Timeouts and ambiguous errors go to `PendingConfirmation`. The only exit from `Failed` is to `ManualReview`, when a supplier booking is found afterwards (ADR 0040); it is never charged once the hold was released.
3. Reconciliation queries the supplier by our client reference. **The book call is never resubmitted.**
4. Payment is voided only once the booking is known not to exist (`Failed`), never from `PendingConfirmation`.
5. Capture happens only for chargeable items: `Fulfilled` flights (tickets issued, ADR 0036) and `Confirmed` hotels. Capture amount = sum of their prices (partial capture otherwise). A flight is never charged for a PNR alone.
7. Ticketing and the compensating supplier cancellation are sent at most once per attempt (saved before the call). An unknown outcome is looked up by our reference, never resubmitted (ADR 0036).
6. All transitions are idempotent. Re-applying the same event (e.g. a duplicate webhook or reconciliation result) is a no-op.

## Background jobs (Worker)
| Job | Trigger | Action |
|---|---|---|
| Reconcile pending bookings (`orders.reconcile-bookings`, built) | Items `PendingConfirmation`, or still `Booking` after `Orders:BookingReconciliation:LookupAfter` (5 min) | Look up by our reference, never book. Found: `Confirmed`, then the charge. Not found after `NotFoundConclusiveAfter` (15 min since booking started): `Failed`, then the release. Unknown after `ManualReviewAfter` (24 h): `ManualReview` and the `BookingUnresolved` alert. `CancellationPending` items are watched by `orders.watch-ticketing` (ADR 0037) |
| Expire unpaid orders (`orders.expire-unpaid`, built) | An item `AwaitingPayment` whose offer expired | With no live payment attempt: `AwaitingPayment → Abandoned`. With an authorized hold or an unfinished challenge: a timeline note plus `OrderPaymentReleaseRequested` (once), and the order waits. With an unknown outcome, a void in progress or a manual review: it waits |
| Reconcile payment attempts (`payments.reconcile-attempts`, built) | Open attempts; holds Orders will not use | Look up by our reference; void the hold once (see payment lifecycle) |
| Orders outbox (`orders.outbox`, built) | Pending Orders integration events | Deliver to in-process handlers at least once, oldest first, with back-off; given up after 10 attempts (`FailedAt`, error log) |
| Authorization expiry guard | Authorized payments approaching expiry | Alert/escalate (should not occur for instant flows) |
| Watch ticketing (`orders.watch-ticketing`, built, ADR 0036) | Every 30 s, `Orders:Ticketing`, only orders with work due: flights awaiting tickets on an unsettled order booked over 5 min ago, `Ticketing` items whose lookup is due, deadlines inside the warning window not yet warned, `FulfilmentFailed` items whose supplier cancellation is open and due | It does four things: (1) issues tickets for a flight confirmed outside checkout, 5 min after booking started; (2) looks up unanswered ticketing after `LookupAfter` (5 min), where issued → `Fulfilled` and charged, and cancelled, not found or unticketed after `NotIssuedConclusiveAfter` (15 min) → `FulfilmentFailed`, otherwise backing off from 30 s to 30 min, with `TicketingUnresolved` once after 24 h; (3) raises `TicketingDeadlineApproaching` once, 2 h before the deadline; (4) cancels a failed item's booking (saved first, looked up after an unknown outcome, sent again while still active, which voids late tickets), settles it as cancelled, refused or unresolved (24 h after the failure), and releases the hold in the same save, with `TicketIssuedAfterFailure` and `SupplierCancelUnresolved` alerts. (5) ADR 0037: looks up a staff cancellation whose answer was lost (`CancellationPending`, after 5 min): cancelled → settled, still active → sent again (saved first), not found and never ticketed after 15 min → cancelled, otherwise backs off; `SupplierCancelUnresolved` once after 24 h, `TicketIssuedAfterCancelRequest` if tickets turn up |
| Delete expired selections (`flights.purge-expired-selections`, `hotels.purge-expired-selections`, built, ADR 0060) | Hourly; an offer expired 7 days ago | Ask Orders which are used: those stay for ever, the others are deleted, 200 at a time |
| Delete processed messages (`orders.`, `payments.` and `customers.purge-processed-messages`, built, ADR 0060) | Hourly; processed 7 days ago | Outbox rows, and inbox marks whose message no outbox still holds unprocessed |
| Voucher / e-ticket document | Fulfilled items | Comes with the e-ticket (CUS-16) |

**Before the order exists (Phase 2).** The customer's selected offer (`SelectedOffer`) is revalidated with its own small state machine: `Selected` → `Confirmed` / `PriceChanged` → `Confirmed`, or `Expired` / `SoldOut`. A changed price becomes a quote the customer accepts by id. The selection also keeps the supplier's fare facts as last seen (price breakdown, baggage, conditions, validating carrier, ticketing deadline) for booking and receipts. This pre-order artefact has no booking timeline. When the Order is created (Phase 3), it must snapshot the agreed price, the accepted quote id and the acceptance instant onto the order and its timeline, as consent evidence. Only a `Confirmed` selection from a fresh revalidation may be booked.

Related: [payment lifecycle](payment-lifecycle.md), [failure scenarios](../quality/failure-scenarios.md).
