# 0054. Promo codes: maker-checker, one use per order, and the discount in the price snapshot

- **Status:** Accepted (2027-01-01, Claude, delegated: the customer-site plan's defaults). Limits, who may approve, and whether a discount is shown on documents wait for the product owner (Q33, CQ-8).
- **Date:** 2027-01-01
- **Deciders:** Product owner (delegated defaults, customer-site plan approved for delivery)
- **Related:**
  - Amends [0015](0015-synchronous-cross-module-commands-for-checkout.md) (one more synchronous command) and [0038](0038-pricing-module-markup-and-service-fee-rules.md) §2 (who may use the Pricing contracts) and §7 (the price invariant and the refund).
  - [0005](0005-order-aggregate-and-booking-orchestration.md), [0040](0040-late-bookings-outbox-replay-and-supplier-redaction.md) (late settlements), [0010](0010-money-currency-and-time.md) (rounding).
  - `docs/product/customer-site-plan.md` chunk C7; backlog CUS-26; failure scenarios F-146 to F-154; runbook `pricing-rules.md`.

## Context

The business wants promo codes. A discount changes what we charge, so it is subject to the same rules as the markup: computed on the server, approved by two people, and never changing silently while a customer pays. A code also has limits, which parallel customers must not be able to pass.

## Decision

1. **Pricing owns the codes and their uses.** A `PromoCode` has a code (4 to 20 of `A-Z 0-9 -`), a product (Flight, Hotel or Any), one currency (never converted), a percent (0.01 to 99.99, with an optional cap) or a fixed amount, an optional minimum spend, dates, a total limit (required, 1 to 1,000,000) and a limit per customer (default 1). Its terms never change: a wrong code is retired and another is proposed.
2. **Maker-checker as in ADR 0038:** `pricing.propose` proposes (with an `Idempotency-Key`), a different person with `pricing.approve` approves or rejects within 7 days, only the proposer withdraws. One person retires a code, because that only stops new uses. Every step is audited in the same save.
3. **Customers apply a code to their own unpaid order.** They send only the code. Every code that is not usable (unknown, proposed, retired, ended, not started, fully used) gets the same answer, `Invalid`, before anything else is checked, so codes cannot be discovered. A usable code that does not fit the order says why.
4. **Reserving is a synchronous command, `IPromoCodes.ReserveAsync`** (amends ADR 0015: the customer waits for the new total). It is idempotent by order: an order holds at most one use (a unique filtered index on `OrderId`), and repeating the call, or swapping the code, changes that one row in one save. Uses are counted under the code's rowversion, so parallel customers cannot pass a limit. If Pricing cannot be read, the answer is 503 and nothing is discounted or charged. Orders may reference `Modules.Pricing.Contracts` for `IPromoCodes` only; `ICustomerPricing` stays with Flights and Hotels (architecture tests).
5. **The discount is part of the item's price:** total = supplier + markup + service fee − discount, above zero (domain invariant and CHECK). It is computed on the total before the discount, without amounts payable at the property, rounded once (ADR 0010). It is our cost: the supplier's net price is unchanged. An order from the site has one item, and the discount is that item's.
6. **Checkout always asks Pricing again,** also when the price did not change, which puts right an order and a use left apart by a failure between their two saves. If the total is not the one the order showed (another discount, no discount, or the same discount on a newly accepted price), the new total is saved and checkout answers 422 `promo-discount-changed`; nothing is authorised until the customer pays again. A code an order already holds keeps its terms even if it ended or was retired meanwhile.
7. **The code is locked once a payment attempt is live** (409 `payment-started`).
8. **Settling a use is asynchronous,** from the outbox: a booked order redeems it; an order that is abandoned, not booked, cancelled before it was charged, or whose code was removed gives it back. `OrderPromoCodeRemoved` carries the order's revision, and Pricing ignores one older than the use, so a late event never gives back a code applied again. Handlers act on the current state, so duplicates do nothing. A late settlement (ADR 0040) redeems a use already given back, even past the limit, and logs a warning.
9. **Refunds** (amends ADR 0038 §7): the customer gets back what ADR 0038 gives, less `round(discount × refunded gross ÷ total before the discount)`, floored at 0 and capped at what they paid. A full refund is exactly what was paid. A cancelled booking does not give the use back.

## Consequences

**Positive**
- The customer never pays a total they were not shown, and a use is never counted twice.
- Payments is unchanged: it authorises and captures the order's total, as before.

**Negative / trade-offs**
- Paying after a fare change with a code takes one more step: accept the fare, see the new total, pay.
- A customer who removes the code in another tab, then pays from the first one, is charged the full total the server holds. It is their own change, and the order shows it.
- `AddItemPromoDiscount` replaces a CHECK on a shared table: the Api, the Worker and the migration are deployed together (as ADR 0038).
- Counting uses on one row makes parallel customers of one very popular code retry (5 times, then 503).

## Alternatives considered

| Option | Why not chosen |
|---|---|
| A separate Promotions module | Same people, permissions, currency and rounding rules as Pricing; a seventh schema for two tables |
| The discount as a negative markup or service fee | Hides who bears it, and breaks the refund shares and the pricing rule's snapshot |
| Count a use only when the order is booked | Parallel customers pass the limit, and the last one loses the discount after paying |
| Reserve through the outbox | The customer must see the new total before paying |
| Say exactly why a code is not usable | Lets anyone test which codes exist |
