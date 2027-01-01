# 0038. Pricing module: markup and service-fee rules with maker-checker

- **Status:** Accepted (2026-12-23). Claude makes architecture defaults and records them here (product owner's standing decision, 2026-12-22). The product owner reviews it with batch 2's PR. Amended by [0054](0054-promo-codes.md): §2 (Orders uses `IPromoCodes`) and §7 (the discount in the price and the refund).
- **Date:** 2026-12-23
- **Deciders:** Product owner; engineering lead
- **Related:**
  - [0002](0002-modular-monolith-and-module-boundaries.md), [0010](0010-money-currency-and-time.md) (minor-unit rounding), [0015](0015-synchronous-cross-module-commands-for-checkout.md), [0022](0022-staff-access-module-and-audit-log.md) (maker-checker and audit), [0030](0030-hotels-product.md).
  - [0027](0027-refunds-and-cancellations.md): the §3 refund formula is extended for markup and service fee (see §7).
  - Failure scenarios F-05 to F-09, F-37, F-39 and F-67. Backlog BIZ-03, CUS-06 and ADM-13. Open question Q18 (rates, disclosure and refundability), with the defaults below.

## Context

We are merchant of record (Q1) and so far charge customers exactly the supplier's price. To earn a margin we need a markup and a service fee, set by staff without a deployment, and changed under maker-checker because the security rules list markup changes as a high-risk admin action. Prices must stay server-side (non-negotiable 3), suppliers must be paid and checked against their own (net) price, and a change made while a customer is checking out must never silently change what they pay.

## Decision

1. **A new module, Pricing** (`Modules.Pricing` and `Modules.Pricing.Contracts`, schema `pricing`, connection string `Pricing`). It owns the rules, the proposed changes and its audit log. Both hosts register it (Flights and Hotels are composed in both); only the Api maps its staff endpoints (`/api/admin/v1/pricing`).
2. **Customer pricing is a query, not a command.** `ICustomerPricing.PriceAsync(IReadOnlyList<PriceRequest>)` reads the active rules once for the whole batch (one indexed read, no cache) and computes the charges per request: markup, per-passenger markups when a breakdown is given, service fee, and the rule id and version. Only Flights and Hotels use it (architecture test). It **fails closed**: if the rules cannot be read it throws `PricingUnavailableException`, a `TryAgainException`, so the Api answers 503 try-again. Callers never fall back to zero charges.
3. **Rules.** A rule has a scope (product; currency, required; for flights an optional route, both airports, matched in the outbound direction only, and an optional cabin) and terms (markup percent 0–100 with at most 2 decimals; a fixed markup per passenger for flights or per stay for hotels; a service fee per booking, plus per passenger for flights only). Fixed amounts are 0–10000, in the currency's minor units. No negative values: discounts are promotions (Q17). One active rule per scope (a unique filtered index). Matching picks one rule, never stacked: route and cabin, then route, then cabin, then the product default. No rule in the offer's currency means zero markup and fee; a rule is never converted (no FX, Q5). There is no seed data, so with no approved rule prices are unchanged.
4. **Computation** (pure `PriceCalculator`). Flights with a breakdown: per passenger of each entry, `round(percent × (base + taxes) + fixed)`, and the markup is their sum times the counts. Without a breakdown: `round(percent × supplier total + fixed × passengers)`. Hotels: `round(percent × prepaid total + fixed)`; amounts payable at the property are never marked up. Service fee: `per booking + per passenger × passengers` (infants count). Each customer-facing amount is rounded once, half away from zero, to the ISO minor units (`CurrencyMinorUnits`, `Money.RoundToMinorUnits`; TND has 3, JPY 0), so the lines add up exactly to the customer total = supplier total + markup + fee.
5. **Maker-checker** (modelled on Access's role change requests). A `PricingChange` (Create, Update or Retire) is proposed with a ticket reason under an `Idempotency-Key` (unique per requester in the database; a replay returns 200 with the same change, the same key with another proposal 409). One pending change per scope (a unique filtered index). A different staff member, compared by staff id and by workforce account, approves it within 7 days, and the approval applies it in the same save: Create inserts the rule (refused if the scope has an active rule), Update sets the terms and Version + 1 (refused unless the rule is still at the proposal's base version), Retire retires it. An approver who is not the requester may reject; only the requester withdraws. A pending change past 7 days is expired by the system when a new proposal for its scope arrives. Rules and changes carry a rowversion, so of two parallel decisions exactly one applies and the other gets 409. Every proposal, decision, withdrawal and expiry is audited in `pricing.AuditEntries` in the same save (term summaries, never personal data); self-approval and withdrawal refusals are security events.
6. **Permissions and roles.** `pricing.read`, `pricing.propose` and `pricing.approve`. A new role **Commercial** (pricing.read, pricing.propose; no order access, as it needs none) proposes; **Finance** (+ pricing.read, pricing.approve) approves; Administrator holds all permissions.
7. **Snapshots and refunds.** The charges are snapshotted at selection and compared again at revalidation: a change in markup or fee, with the same supplier price, is a price change the customer must accept (F-05). The order item keeps supplier price, markup, service fee and the rule reference, with the invariant agreed = supplier + markup + fee. Supplier-facing calls send and check the net supplier price; the payment is the customer total. The ADR 0027 §3 refund becomes: `s = min(supplier refund, supplier price)`, plus the markup in proportion `round(markup × s / supplier price)`, plus the service fee when `Refunds:RefundServiceFee` (default true), less the cancellation fee, floored at 0 and capped at the agreed price. With zero rates the result equals the previous formula. A hotel stay refunds the greater of its rate's terms and this same formula applied to the supplier's refund (with no cancellation fee), so a supplier refund of the net price returns the customer's markup too.

## Consequences

**Positive**
- Margins are configurable at run time, with maker-checker, audit and no deployment.
- Approved changes apply to the next search at once (no cache), and never silently to a customer mid-checkout.
- With no rules, behaviour is identical to before, so the change is safe to deploy dark.

**Negative / trade-offs**
- One more database read per search, selection and revalidation (batched, indexed).
- `AddItemPriceBreakdown` adds the NOT NULL price columns and their CHECK in one release, not expand/contract: an older Api or Worker inserting an order item would violate the CHECK, so both hosts must be deployed together with the migration. This is acceptable only because there is no production deployment yet (Q2); after the first release, such changes are expand/contract.
- Pricing is now on the booking path: if its schema is unavailable, search and selection fail with 503 instead of selling at the wrong price.
- An approver's own permissions are checked by policy at decision time, but Pricing cannot see whether the requester still holds `pricing.propose` (Access does not expose that): a departed requester's pending change can still be approved. Rejecting it is the remedy; revisit if Access publishes such a query.

**Follow-ups**
- Q18: the actual rates, whether the markup is disclosed separately, service-fee refundability, the markup basis, infants, and who proposes and approves.
- Promotions and discounts (Q17), FX (Q5), per-hotel rules and an admin price preview are out of scope.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| Markup inside Flights and Hotels | Two copies of the rules, the maker-checker and the audit; no single place to change prices. |
| Configuration (appsettings / Key Vault) | No maker-checker or audit trail, needs a deployment, and is not per route or cabin. |
| Cache the rules (HybridCache) | One indexed read is cheap; a cache would delay approved changes and adds invalidation. Can be added later. |
| Fall back to zero charges when the rules are unreadable | Would sell below margin silently; failing closed is safer. |
| Stack every matching rule | Hard to reason about and to explain to approvers; one most-specific rule is predictable. |
