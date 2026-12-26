# Pricing rules: markup and service fee

**When:** a markup or service fee is introduced, changed or removed; or customers get "try again" (503 `try-again`) on every search.
**Owner:** the Commercial role proposes (`pricing.propose`); Finance approves (`pricing.approve`). Every change needs **two** people (maker-checker). Background: ADR 0038.

## Rules
- **One rule per offer, never stacked.** A rule's scope is a product (Flight or Hotel) and a currency, and for flights optionally a route (both airports, outbound direction only) and a cabin. The most specific active rule for the offer's product and currency applies: route and cabin, then route, then cabin, then the product default.
- **No rule means nothing added.** An offer in a currency with no rule gets zero markup and zero fee. Amounts are never converted between currencies (no FX, Q5). There is no seed data: a new environment adds nothing until rules are approved.
- **Terms:** a markup percent (0 to 100, up to 2 decimals) plus a fixed markup (per passenger for flights, per stay for hotels), and a service fee per booking plus, for flights, per passenger (infants count). Fixed amounts are 0 to 10000, with no more decimals than the currency has (TND 3, JPY 0). Nothing is negative: discounts are promotions (Q17).
- **Customers see** the fare (markup included), the service fee and the total, never the markup or our net price (Internal data). Staff see the full make-up on the order (`price`: supplier price, markup, fee, rule and version).
- **When it applies:** from the approval on, at the next search, selection or revalidation. A customer who selected before the approval sees a price change at checkout and accepts it before paying (F-05). An order already authorized is never repriced.

## Steps
In admin-web, all of this is under "Pricing rules".

1. **Propose:** `POST /api/admin/v1/pricing/changes` with an `Idempotency-Key` header and a ticket reference.
   - **New rule:** `{ "kind": "Create", "product": "Flight", "currency": "TND", "origin": "TUN", "destination": "CDG", "cabin": null, "markupPercent": "8", "markupFixed": "2.000", "serviceFeePerBooking": "5.000", "serviceFeePerPassenger": "0", "reason": "<ticket>" }`.
   - **Change:** `"kind": "Update"` with the rule's `ruleId`, the `baseVersion` you read, its unchanged scope and the new terms.
   - **Retire:** `"kind": "Retire"` with `ruleId`, `baseVersion` and its scope.
   - Answers: 201 (proposed), 200 (the same request sent again), 409 `idempotency-conflict` (the same key with another body: send it as a new request), 409 `pricing-change-pending` (a change for this scope is already waiting: decide or withdraw it first), 409 `pricing-rule-exists` (propose an update instead), 409 `stale-proposal` (the rule changed since you read it: reload and propose again), 400 `invalid-request` (check the scope, the amounts and their decimals).
2. **Approve or reject:** a **different** person uses `POST /api/admin/v1/pricing/changes/{changeId}/decisions` with `{ "approve": true|false, "reason": "<ticket>" }`. Nobody decides their own change (403 `self-approval-not-allowed`, compared by staff id and by account). A change waits at most 7 days (`request-expired`); after that, propose it again. An approval applies the change in the same save.
3. **Withdraw:** only the proposer, with `POST /api/admin/v1/pricing/changes/{changeId}/withdrawal` and a ticket reference.

`GET /api/admin/v1/pricing/rules` lists active rules (`?product=&currency=`); `GET /api/admin/v1/pricing/changes` lists pending changes (`?status=Approved|Rejected|Withdrawn|Expired` for others).

## Pricing unavailable
Search, selection and revalidation **fail closed**: if the rules cannot be read, customers get 503 `try-again`, never prices without our charges (F-06).
1. Check the Api's and the Worker's `Pricing` connection string (user-secrets locally, Key Vault in Azure) and that the database is reachable.
2. Check that the `pricing` schema's migrations are applied (`dotnet ef migrations list --project src/backend/Modules/Pricing/Modules.Pricing`). They are never applied at startup.
3. Nothing needs replaying: customers search again once it is back.

## Audit and security
- Audit actions in `pricing.AuditEntries`, written in the same save: `pricing.change.propose`, `pricing.change.approve`, `pricing.change.reject`, `pricing.change.withdraw` and `pricing.change.expire` (actor "system"), with before and after terms.
- A refused self-approval or someone else's withdrawal is logged as the `PricingChangeRefused` security event.

## Do not
- Do not edit `pricing.PricingRules` or `pricing.PricingChanges` in the database. That skips maker-checker and the audit, and prices already shown would no longer match their rule version.
- Do not put a rule in a currency you do not sell in to "convert" prices: rules never convert.
