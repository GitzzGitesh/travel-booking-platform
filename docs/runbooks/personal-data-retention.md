# Personal data: document keys, purge, legal hold and payment-attempt alerts

**Alert:** (to be wired with observability) the Worker job `customers.purge-personal-data` has not completed for 24 hours; travellers' documents failing with `documents-unavailable` (503); or `PaymentAttemptLimitRepeated` (Error) in the Api logs.
**Severity:** P2 for a stopped purge (retention promises at risk) or unavailable documents (customers cannot complete checkout); P3 for `PaymentAttemptLimitRepeated`.  **Owner:** platform operations, with privacy/legal for legal holds and fraud operations for the review list
**Customer impact:** a stopped purge has none that is visible. Unavailable documents block checkout for bookings whose supplier requires documents. A customer at the attempt limit sees a generic "payment could not be completed" message, and their order stays AwaitingPayment until it expires.

Background: ADR 0020, ADR 0051 (account data), Q9, Q10 and Q26 in `docs/requirements/open-questions.md`, `docs/architecture/security.md`.

## Configuration: the document key
- `Customers:DocumentEncryption:ActiveKeyId`: the id of the key used for new documents, e.g. `kek-2026-09`.
- `Customers:DocumentEncryption:Keys:{id}`: base64 of 32 random bytes, one entry per key id still in use.
- Locally: `dotnet user-secrets set "Customers:DocumentEncryption:Keys:kek-local" "<base64>" --project src/backend/Hosts/Api` (the same for the Worker), plus the `ActiveKeyId`. In Azure: a Key Vault secret per key, read through managed identity. **Never** put a key in `appsettings*.json`, Git, tickets or chat.
- Without a usable key, no document is stored. Customers get 503 `documents-unavailable`, and nothing else breaks.
- **Rotation (monthly):** add a new key under a new id (e.g. `kek-2026-10`), then switch `ActiveKeyId`. Keep an old id configured while live documents use it: `customers.TravelDocuments` rows with that `KeyId` and `ShreddedAt` null. Those are all shredded within 30 days after their last flight.
- **Retiring a key:** row shredding does not reach database backups or exports. A backup taken before a shred stays readable while the key that wrapped it exists. Destroy an old key, in configuration **and** in Key Vault including soft-deleted versions, only when both are true: no live document uses it, and the backup retention window has passed since the last of its documents was shredded. Record the destruction in the change log. Removing a key early makes its documents unreadable, the same as shredding them.
- The host refuses to start if a configured key is not 32 bytes of base64, or if `ActiveKeyId` names no configured key.
- **Suspected key leak:** rotate as above at once, and escalate to security and privacy. Documents wrapped with the leaked key stay readable to whoever holds it until they are shredded.

## Diagnose
All queries are read-only.
1. The purge job: `customers.JobLeases` for `customers.purge-personal-data` (last holder and expiry), and the Worker logs.
2. Sets due but not purged: `customers.TravellerSets` with `LegalHold = 0` and `AnonymisedAt` null and `RetainUntil` in the past, or with live documents past `DocumentsRetainUntil`.
3. Abandoned orders: an `OrderAbandoned` message in `orders.OutboxMessages` (processed, or failed with `LastError`), and its row in `customers.InboxMessages` (handler `customers.order-abandoned`). Consumed means the set's dates were shortened (a `ShortenedForAbandonedOrder` retention event) and its documents were shredded unless a legal hold applies.
4. What happened to a set: `customers.RetentionEvents` by `OrderId` (holds, shredding, anonymisation, with actor and reason) and `customers.DocumentAccessLog` by `DocumentId` (every store, read and shred, with the correlation id). Neither ever contains personal data.
5. The review list (Q10): customers with at least `Payments:AttemptLimits:AlertAfterTrips` refusals (default 3) in 24 hours, from `payments.AttemptLimitTrips` grouped by `CustomerId`. The admin view comes with staff identity. Until then, query read-only.

## Resolve
### Purge stopped
Check that the Worker is running with the Customers connection string. A failing run leaves everything as it was, and the next run catches up, because the purge is idempotent. There is no manual purge: fix the Worker.

### Legal hold (litigation, dispute, authority request)
Holds are placed on instruction from legal only, with a ticket reference as the reason (never personal data). A held set is neither purged nor changed.

**Place:** `PUT /api/admin/v1/orders/{orderId}/legal-hold` with `{ "hold": true, "reason": "<case or ticket reference>" }` (admin-web: **Legal hold** on the order page).
- It needs the `personal-data.legal-hold` permission (the Privacy role).
- It is recorded as a retention event and in the audit log, in the same save. Repeating it changes nothing.

**Release (ADR 0026, maker-checker):** never one person's step (`hold: false` is refused with `release-requires-approval`).
1. A Privacy staff member requests it: `POST /api/admin/v1/orders/{orderId}/legal-hold/release-requests` with a case reference. The hold stays in force. One pending request per order.
2. A **different** person with `personal-data.legal-hold.approve` (the Legal role, or an administrator) decides: `POST /api/admin/v1/legal-hold/release-requests/{requestId}/decision` with `{ "approve": true|false, "reason": ... }`. Their list is `GET /api/admin/v1/legal-hold/release-requests` (admin-web: **Legal-hold releases**). Nobody approves their own request (by staff id or account); a request older than 7 days can only be rejected.
3. Only the requester may withdraw it: `POST .../release-requests/{requestId}/withdrawal`.
4. On approval the hold is released, and the purge waits until after `Customers:Retention:LegalHoldReleaseGraceDays` (30 days by default, **pending legal confirmation**). To undo a mistaken release, place the hold again within that period.

`GET /api/admin/v1/orders/{orderId}/legal-hold` shows the hold, a pending request and the purge date. Never edit `LegalHold`, `PurgeNotBefore` or `LegalHoldReleaseRequests` in the database: that skips maker-checker and the record.

The review list for repeated payment-limit refusals (Q10) is `GET /api/admin/v1/payments/attempt-limit-reviews` (`payments.read`).

### `PaymentAttemptLimitRepeated`
A customer reached the payment-attempt limit repeatedly: possible card testing. Look at their attempts (`payments.PaymentAttempts` by `CustomerId`) and at Stripe Radar for the same payments. There is no automatic block in the MVP (Q10). Decide with fraud operations, and record the outcome in the ticket.

### Account data: profile, saved travellers, marketing consent (ADR 0051)
- **Independent of order copies.** `customers.Profiles` and `customers.SavedTravellers` belong to the customer, not to an order. A traveller given for an order is copied into that order's `TravellerSets`/`Travellers` and follows the order's retention above; deleting a saved traveller (or the profile) never changes a booking, and the purge never touches account data.
- **Retention (default until Q26):** kept until the customer deletes it on `/account` (hard deletes, each audited in `customers.AuditEntries` as `customer.profile.erased` or `customer.saved-traveller.deleted`, with field names only). There is no automatic purge of account data yet.
- **Erasure or closure request through Help:** ask the customer to sign in and delete their details and each saved traveller on `/account` (**Remove my details**, **Delete** on each traveller). Each delete is audited in the same transaction. Do **not** delete these rows by hand in the database: a manual delete leaves no audit entry and has no authorization or maker-checker. If the customer cannot sign in, record the request in the ticket and escalate to the privacy owner; the audited staff erasure tool is backlog item CMP-03 (data-subject requests). Keep `customers.MarketingConsents` (evidence of consent and withdrawal) unless counsel says otherwise (Q26, Q27). Order copies follow the order's retention, and a legal hold still applies to them.
- **Marketing:** the latest `customers.MarketingConsents` row per customer and channel is the current state. Nothing sends marketing email yet; a future sender must also require a contact email.
- **Asked on the account page (ADR 0062):** the log event `AccountDeletionRequested` names the customer id, and `customers.AccountDeletionRequests` holds the request and its date. There is no staff screen yet (KI-4). Check for open bookings, refunds and legal holds, then escalate to the privacy owner with the customer id. The customer can withdraw until it is done, so read the table again before acting. The wishlist, alerts, devices and read notices are account data: they go with the account.

## Do NOT
- Do not decrypt or export documents for investigation. Every read is audited, and none is needed to diagnose.
- Do not update or delete `RetentionEvents`, `DocumentAccessLog`, `AttemptLimitTrips`, `MarketingConsents` or `AuditEntries` rows. They are append-only evidence.
- Do not change retention dates or `LegalHold` in the database by hand.
- Do not raise the attempt limits for one customer. The limits are global configuration.

## Escalate
Privacy/legal for holds, erasure requests and anything touching the retention periods (the final financial retention period is for counsel, Q14). Security for key incidents. Fraud operations for the review list.
