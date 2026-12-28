# Booking stuck in PendingConfirmation or ManualReview

**Alert:** `BookingUnresolved` (a booking still unknown 24 hours after it started), `BookingMismatch` (a supplier booking not as agreed), `BookingFoundAfterFailure` (a booking found after it was concluded absent; ADR 0040); or the Worker job `orders.reconcile-bookings` not completing.
**Severity:** P2 (the customer's funds are held and they do not know whether they are booked); P1 for `BookingFoundAfterFailure` (booked, but the hold may already be released).  **Owner:** booking operations
**Customer impact:** the order shows as pending. Nothing is charged, and the hold stays on the card until the booking is settled.

Background: ADR 0005, ADR 0021, `docs/architecture/booking-lifecycle.md`.

## Diagnose
All queries are read-only.
1. The order: `orders.FlightOrderItems` by `OrderId`, giving `Status`, `BookingStartedAt`, `ProviderId` and `SupplierLocator`. The item id is our client reference at the supplier.
2. Its history: `orders.OrderTimeline` by `OrderId`, in `Id` order, giving each attempt and lookup with its actor and correlation id. Search the Api and Worker logs by that correlation id and by the item id (never by names).
3. The job: `orders.JobLeases` for `orders.reconcile-bookings`, and Worker log lines "Reconciling the bookings of order …".
4. The payment: `payments.PaymentAttempts` by `OrderId`. It should be Authorized, with no capture or release requested while the booking is unsettled.

## Resolve
- **PendingConfirmation, job running:** wait. The job looks the booking up by our reference, first after 30 seconds and then backing off up to every 30 minutes. Found means Confirmed and then the charge. Not found after 15 minutes since the booking started means Failed and then the release. If the supplier's lookup keeps failing (an outage), the item stays pending. That is safe.
- **ManualReview (`BookingUnresolved` or `BookingMismatch`):** check the booking in the supplier's own tool, using the client reference (the item id) or the locator.
  - If the supplier holds a booking **as agreed** (price, passengers, flights), it must be confirmed.
  - If it holds **none**, it must be failed, and the hold released.
  - If it holds a booking **not as agreed**, escalate to the supplier desk before anything else.

  **Check it with the supplier:** `POST /api/admin/v1/orders/{orderId}/items/{itemId}/review-checks` with a ticket reference as the reason. This needs the `bookings.review.resolve` permission. It looks the booking up by our reference and settles it only on what the supplier holds:
  - found as agreed: Confirmed, then charged;
  - absent after the consistency window: Failed, then released;
  - anything else: it stays in review, with the check on the timeline.

  The payment's settlement and the audit entry are saved with it. A booking that exists but not as agreed stays in review: escalate it to the supplier desk, then **record the outcome** (ADR 0025): `POST /api/admin/v1/orders/{orderId}/items/{itemId}/review-outcomes` (admin-web: **Record an outcome** on the order page), with a ticket reference:
  - `CancelledAtSupplier` with the desk's cancellation reference (`supplierReference`), only for a booking seen not as agreed: the item is Failed, nothing is charged for it, and the hold follows the order's settlement. Record any supplier fee on the ticket for finance.
  - `AcceptAsBooked`, only after comparing the supplier's booking with the order: `sameTravellersAndFlights` and `priceNotAboveAgreed` must both be true. The item is confirmed under the seen supplier reference, and the agreed price is charged, never more. A higher supplier price is never absorbed today (`Orders:Review:AbsorbIncreaseUpTo` is none): cancel it at the supplier instead. Both are refused (`no-supplier-booking-seen`) when no booking was seen under our reference: such an item (outcome unknown) leaves review only through the supplier check, never by a statement that releases the hold.
  - The customer gets the matching notice (ADR 0024).

  **Deadline:** the payment hold lapses about 7 days after authorization (`payments.PaymentAttempts.CreatedAt`). A confirmed booking must be charged before then.
- **`BookingFoundAfterFailure` (ADR 0040):** the supplier holds a booking for an item we had concluded not booked. The item is back in `ManualReview` with the supplier booking on the timeline, and admin-web lists it in the **Booked after release** queue (`GET /api/admin/v1/orders?itemStatus=BookedAfterRelease`). It is never charged or ticketed, and the customer still sees "not booked, not charged". The order page shows a banner saying whether the payment hold was released.
  1. **Hold released** (the usual case; Q24 default: cancel it, since it cannot be charged):
     - **Flight:** **Cancel at the supplier** on the order page, with a ticket reference (`POST /api/admin/v1/orders/{orderId}/items/{itemId}/supplier-cancellations`, permission `bookings.review.resolve`). The item is saved `CancellationPending` and audited before anything is sent. The answer is 202 while the supplier's answer is awaited (the Worker's `orders.watch-ticketing` looks it up by our reference), or 200 once settled. Once cancelled, the timeline says "never charged; no refund due", and no customer notice is sent. A repeat gets 409 `not-booked-after-release` with where the item stands.
     - **Refused by the supplier** (`SupplierCancellationRefused`): a ticketed booking returns to review. Cancel it at the supplier's desk, then **Record an outcome** `CancelledAtSupplier` with the desk reference. An unticketed one lapses to `Cancelled` by itself.
     - **Hotel:** there is no supplier cancel. Cancel it at the supplier's desk, then record `CancelledAtSupplier` with the desk reference.
     - **Accept as booked** is refused (409 `hold-released`) and not offered in admin-web. A desk record for a late flight before the supplier refused is 409 `supplier-cancel-first`.
  2. **Hold still held:** decide as for any review: accept it (charged at the agreed price, after both confirmations) or cancel it as above.
  3. **Residual case:** if the late outcome could not be saved at all, the Worker logs "Booking outcomes for order … could not be saved after concurrent changes" (Warning) and the item stays `Failed` with no queue entry. Cancel the booking at the supplier's desk by our reference, and escalate to engineering with the order and item ids.

## Do NOT
- Do not book again at the supplier for a pending item. The first booking may exist; a second one would double-book the customer.
- Do not capture or void by hand at the payment provider. Settlement follows the booking's state through the outbox.
- Do not edit `FlightOrderItems` or delete timeline rows.

## Escalate
Booking engineering and the supplier desk, with the order id, the item id (our reference), the locator and the correlation ids from the timeline.

## Flight ticketing (ADR 0036)
A booked flight (`Confirmed`, PNR held) is charged only once its tickets are issued (`Fulfilled`). The Worker job `orders.watch-ticketing` handles the rest. Alerts (log event names):

| Alert | Meaning | What to do |
|---|---|---|
| `TicketingDeadlineApproaching` | Tickets not issued, the supplier's deadline is under 2 h away | Check the item in admin-web (status `Ticketing` or `Confirmed`, the deadline in the Tickets column). If the supplier desk shows the tickets, note the numbers on the case; never issue them a second time from the desk without checking our reference first |
| `TicketingUnresolved` | The ticketing outcome is still unknown 24 h after it was requested | Ask the supplier desk for the booking by our reference (the order item id). Issued → escalate to engineering to record the numbers (no staff action exists yet). Not issued → nothing is charged; it fails automatically once a lookup answers |
| `TicketIssuedAfterFailure` | Tickets exist although ticketing was concluded failed (the hold was released) | The customer was not charged. Contact the supplier desk to void the tickets the same day, or ask the customer whether to keep them (a new payment). Never capture the old hold |
| `SupplierCancelUnresolved` | The cancellation of a failed flight's booking, or a staff cancellation (`CancellationPending`, ADR 0037), is still unknown after 24 h | An unticketed PNR lapses at its deadline at no cost. Confirm with the supplier desk that it is cancelled or lapsed. For a staff cancellation the Worker keeps looking it up; once the desk confirms, it settles by itself at the next lookup. Never cancel it a second time at the desk without checking our reference |

**Do NOT** ask the supplier for tickets again after an unknown outcome, and do not charge a flight that is not `Fulfilled`.

## Staff flight cancellation (ADR 0037)
Staff open a Cancellation case for a flight in admin-web; the server cancels it with the supplier. "Get the refund quote" shows the refund first and changes nothing. The "Cancelling at the supplier" queue lists items still `CancellationPending`.

| Alert | Meaning | What to do |
|---|---|---|
| `SupplierCancellationRefused` | The supplier refused to cancel; the booking stands and the case was closed `Rejected` | If the supplier desk agrees to cancel, record it in admin-web (Cancellation, now with the desk reference and the supplier's refund); a second person approves the refund |
| `SupplierRefundNotStated` | Cancelled, but the supplier stated no refund (or one in another currency); the case waits `AwaitingSupplier` | Get the refund from the supplier desk (or its statement) and record it on the case ("Record the supplier's refund"). Someone else approves it |
| `TicketIssuedAfterCancelRequest` | Tickets turned up on a flight that was being cancelled before ticketing | The Worker sends the cancellation again, which voids them. If they stay, contact the supplier desk the same day; the customer was not charged |
| `SupplierCancellationWithoutCase` | A cancellation settled but its refund case was not found | Escalate to engineering; check the order's refund cases and timeline |
