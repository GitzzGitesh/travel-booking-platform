# 0036. Flight ticketing, and capture only on ticket issue

- **Status:** Accepted (2026-12-22); partly superseded by [0037](0037-staff-flight-cancellation-at-the-supplier-and-refund-quote.md): a staff cancellation is the state `CancellationPending`, not timeline notes. Claude makes architecture defaults and records them here (product owner's standing decision, 2026-12-22). The product owner reviews it with batch 1's PR.
- **Date:** 2026-12-22
- **Deciders:** Product owner; engineering lead
- **Related:** [0005](0005-order-aggregate-and-booking-orchestration.md) (step 3, for flights), [0021](0021-booking-orchestration-supplier-booking-and-capture.md) (§3, §5 and §6, for flights), [0004](0004-supplier-provider-abstraction.md), [0015](0015-synchronous-cross-module-commands-for-checkout.md), [0019](0019-amadeus-first-production-flight-supplier.md), Q1 (we are merchant of record), `docs/architecture/booking-lifecycle.md`, `docs/quality/failure-scenarios.md` (F-16, F-18, F-19, F-45), backlog FLT-03 and FLT-04

## Context
ADR 0021 charges a flight as soon as the supplier confirms the booking. Its mock reported tickets as issued at booking time. Real flight suppliers do not work that way:
- **A booking (PNR) is a held reservation, not a ticket.** The supplier lets it lapse at a ticketing deadline unless tickets are issued.
- **Ticketing is a separate write.** It can be refused (fare gone, price changed), or time out with an unknown result, like any supplier write.

As merchant of record (Q1), charging the customer for a PNR whose tickets are never issued means taking money for nothing and refunding it later. ADR 0005 already noted that deferred ticketing needs its own decision. Its outcome is unknown more often than booking, so it needs the same "reconcile, never resubmit" treatment (non-negotiable 5). A failed ticketing also leaves a live PNR that must be cancelled at the supplier.

## Decision
We will, for flights:

1. **Extend the flight port with two writes,** both behind `ProviderOperation` capabilities, so the core never calls an operation an adapter does not implement:
   - `IssueTicketsAsync`: our client reference, the booking, and the agreed total. Never issues at another price.
   - `CancelBookingAsync`: says whether it cancelled the booking, voided the tickets or refunded them, and what the supplier refunds.

   Only Rejected, InvalidRequest and PriceChanged (for ticketing) are definitive "not done". Anything else, including an exception or a success that names another reference or booking, is **unknown**. Both carry our reference (the order item id) so the supplier can deduplicate. A lookup (`RetrieveBookingAsync`) now also returns the ticketing state, ticket numbers, the ticketing deadline and whether the booking was cancelled.
2. **A supplier that can book but not ticket is not sellable.** Revalidation refuses it before payment (`SupplierCannotBook`), as ADR 0021 §6 does for booking.
3. **Add three item states to the order:**

   | Move | When |
   |---|---|
   | `Confirmed` → `Ticketing` | The tickets are about to be requested |
   | `Ticketing` (or `Confirmed`) → `Fulfilled` | The tickets were issued (at least one number; never overwritten by other numbers) |
   | `Ticketing` → `FulfilmentFailed` | The tickets were definitely not issued |

   - `Confirmed` now means "PNR held" for a flight. `Fulfilled` items may be cancelled like `Confirmed` ones (ADR 0027).
   - Hotels have no ticketing: they stay `Confirmed`.
   - The customer sees the same vocabulary as before. Awaiting or in ticketing shows as `PendingConfirmation`, `Fulfilled` as `Confirmed`, and `FulfilmentFailed` as `Failed` once its supplier cancellation has settled (`PendingConfirmation` until then). Staff see the real states, the ticket numbers and the deadline.
4. **Charge only issued tickets.** Settlement (ADR 0021 §5) waits while any flight is awaiting tickets, in ticketing, or failed with its supplier cancellation still open. It then charges `Fulfilled` flights and `Confirmed` hotels, or releases the hold when none is chargeable. It stays once per order, in the same save (F-25).
   - A flight awaits tickets until it has **ticket numbers**: a "ticketed" status without numbers is not proof.
   - Each item records whether it needs tickets (`TicketsRequired`, set for flights ordered from now on). The migration adds the column as false, so orders from before this ADR keep their meaning: a `Confirmed` flight among them stays chargeable, with no backfill.
   - A failed flight's hold is released only after its booking is cancelled at the supplier (or that is settled otherwise, §6), never while the booking may still stand.
   - **The agreed price is a ceiling for ticketing.** The ticketing request carries it as `MaximumTotalPrice`: the supplier tickets at the booking's own price when it is not above it, and refuses (`PriceChanged`) otherwise. A booking accepted by staff as cheaper (ADR 0025) is therefore ticketed, and nothing is ever ticketed above what the customer agreed to.
5. **Ticketing is sent at most once.**
   - Checkout asks for the tickets right after booking, in the same request: the customer has paid, and the deadline is short.
   - `Ticketing` is saved, with the row version, **before** the call. Only the request that saved it sends.
   - Issued → `Fulfilled`. Definitely not issued → `FulfilmentFailed`. Unknown → stays `Ticketing`, with a timeline note, and is **never asked again**.
6. **The Worker job `orders.watch-ticketing`** (every 30 seconds, `Orders:Ticketing`) does four things:
   - **Issues tickets for a flight confirmed outside checkout** (reconciliation, staff review), once `LookupAfter` (5 min) has passed since booking started.
   - **Looks up unanswered ticketing by our reference** after `LookupAfter`:
     - tickets found → `Fulfilled`;
     - booking cancelled, or not found or still unticketed after `NotIssuedConclusiveAfter` (15 min) → `FulfilmentFailed`;
     - otherwise it backs off (30 s, doubling to 30 min). After `UnresolvedAfter` (24 h) it raises the `TicketingUnresolved` alert, once.
   - **Raises `TicketingDeadlineApproaching`** once, `WarningBefore` (2 h) before the supplier's deadline, if tickets are still not issued.
   - **Compensates a `FulfilmentFailed` item** by cancelling its booking at the supplier, each item from a fresh load of the order, stopping at the first save that loses:
     - the attempt is saved before the call, with the time to look it up (`LookupAfter`); only the pass that saved it sends;
     - an unknown outcome is looked up then: cancelled or gone settles it; still active (ticketed or not) sends the cancellation again (idempotent by our reference), which also voids tickets issued after the failure; anything else backs off;
     - a refusal of an unticketed booking settles it as `Refused`, since an unticketed PNR lapses at its deadline at no cost;
     - tickets found after the failure raise `TicketIssuedAfterFailure` and are never charged; if the supplier then refuses to cancel them, the item settles as `Unresolved` with `SupplierCancelUnresolved`;
     - an outcome still open `UnresolvedAfter` after the failure (not after ticketing started) settles as `Unresolved` with `SupplierCancelUnresolved`.
     - Settling records the outcome (`Cancelled`, `Refused` or `Unresolved`) once and releases the hold in the same save.

   Each step is a timeline entry; supplier cancellation is recorded as notes, not a state. The job lists only orders with work due (issue, lookup, deadline warning or compensation), least recently changed first, so an order that cannot progress never crowds the batch.
7. **The mock** holds bookings unticketed with a 24-hour deadline and issues deterministic `999` + 10-digit ticket numbers. Cancelling it voids tickets with a full refund on the day of issue and refunds them later. It has scenarios for:
   - refused ticketing (F-16);
   - a ticketing timeout, issued (F-18) or not (F-19);
   - a cancellation timeout (F-45).

   The mock keeps its bookings in memory in each process (ADR 0021's limitation). The Worker therefore cannot ticket a mock booking made by the Api, which is why checkout tickets inline.

This supersedes, **for flights only**, ADR 0005's step 3 ("capture confirmed items") and ADR 0021 §3 (Booked is charged), §5 (settlement charges confirmed items) and §6 (the mock's instant ticketing). Everything else in both stands.

## Consequences
**Positive**
- The customer is charged only for tickets that exist, and never above the agreed price. A failed ticketing releases the hold once the booking is cancelled, so no refund is needed.
- Unknown ticketing and cancellation outcomes are reconciled, never resubmitted. Every path is tested (unit, contract and API with SQL Server).
- Staff can see ticket numbers, the deadline and the alerts. Fulfilment is ready for the e-ticket (CUS-16) and for supplier cancellation with a quote (FLT-04, CUS-18).

**Negative / trade-offs**
- Checkout now makes two supplier writes. A slow ticketing call lengthens the checkout response, though the supplier calls keep their own timeouts.
- More states, and one more Worker job.
- The supplier's own cancellation in the staff refund flow (ADR 0027 still records a desk cancellation) and `CancellationPending` are not part of this ADR. They come with batch 1b.

**Follow-ups**
- The Amadeus adapter's ticketing and cancel mapping comes with its booking ADR (ADR 0019, Q6). Until then it stays unsellable.
- Batch 1b: supplier cancellation from the staff refund flow, `CancellationPending`, and the CUS-18 quote.
- An e-ticket document for the customer (CUS-16).

## Alternatives considered

| Option | Why not chosen |
|---|---|
| Keep charging at booking and refund on ticketing failure | Charges for nothing, makes refunds the normal path, and adds refund costs and disputes |
| Ticket from the Worker only, never inline | The mock is in-process, so its bookings are invisible to the Worker. Real suppliers would also add up to 30 s of latency before the customer knows |
| Retry ticketing after an unknown outcome | Breaks non-negotiable 5: a duplicate ticket is a real cost. The lookup by our reference decides instead |
| Model supplier cancellation as its own item state | Nothing in the order flow depends on it yet. A timeline note plus two timestamps is enough until `CancellationPending` (batch 1b) |
