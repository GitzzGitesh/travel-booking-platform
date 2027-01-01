# 0058. Promo codes that customers can see

- **Status:** Accepted (2027-01-01, Claude, delegated: product owner's request of 2027-01-01)
- **Date:** 2027-01-01
- **Deciders:** Product owner ("View all coupons")
- **Related:** amends [0054](0054-promo-codes.md) §3 (codes cannot be discovered). Failure scenario F-158.

## Context

The product owner wants a list of coupons beside the fare summary. ADR 0054 keeps codes undiscoverable, which is right for codes sent to one person or partner.

## Decision

1. **A code is private unless its proposer ticks "Show this code to customers"** (`Listed`, false by default and for every existing code). It is part of the proposal, so the second person approves it too, it is audited, and it never changes afterwards.
2. `GET /api/v1/orders/{orderId}/promo-offers` is for the order's own customer only (404 otherwise). It returns the listed codes that this order could use now: the discount the server would give, the percentage if there is one, and the end date; the largest discount first, 20 at most. It is empty once the order is no longer waiting for payment.
3. **Listing reserves nothing.** Applying one is the same command as typing it, with every check of ADR 0054.

## Consequences

**Positive**
- Private codes stay private, and nobody is offered a code that will not work for their booking.

**Negative / trade-offs**
- A listed code can run out between being shown and being applied; the customer then gets the usual refusal.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| List every active code | Publishes partner and personal codes |
| Show codes that do not fit, greyed out | Tells people about minimum spends and other products; more rules on the page |
