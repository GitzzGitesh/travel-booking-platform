# 0051. Customer account data: profile, saved travellers and marketing consent

- **Status:** Accepted (2026-12-31, Claude, delegated: the customer-site plan's defaults, §2.1). The consent wordings are drafts until counsel answers Q27 (CQ-2); the retention default waits for Q26 (CQ-1).
- **Date:** 2026-12-31
- **Deciders:** Product owner (delegated defaults, customer-site plan approved for delivery)
- **Related:**
  - Extends [0020](0020-traveller-personal-data-store-and-retention.md) §1 (personal data lives in the Customers module). [0002](0002-modular-monolith-and-module-boundaries.md), [0008](0008-identity-and-permissions.md), [0022](0022-staff-access-module-and-audit-log.md) (audit entries in the module's own schema), [0028](0028-customer-web-session-bff.md) (session and CSRF header).
  - `docs/product/customer-site-plan.md` chunk C1; backlog CUS-21, CUS-22, CUS-29, CUS-09; failure scenarios F-125 to F-129; open questions Q26–Q28 (CQ-1 to CQ-3).

## Context

Customers asked for an account page: a name to greet them, a contact email and phone to fill in the next booking, a marketing preference recorded with its wording (R-4: explicit opt-in, timestamp and text version), and saved co-travellers. Until now the Customers module kept only the identity mapping and each order's own traveller set (ADR 0020), which is retained per order and anonymised after travel. Account data has a different life: it belongs to the customer, not to an order, and has no travel date to count retention from.

## Decision

1. **Three tables in schema `customers`**, keyed by our pseudonymous internal customer id, with no foreign key to `customers.Customers` or any other schema:
   - `Profiles` (PK `CustomerId`): `DisplayName` (any script, 60 characters, no control or format characters), `ContactEmail`, `ContactPhone` (E.164), `UpdatedAt`, `RowVersion`. Every field is optional; all empty erases the row.
   - `SavedTravellers` (PK `Id`, chosen by the client per dialog so a retried save is an update): given names and surname (the booking rule: Latin letters), date of birth (from 1900-01-01, not in the future), gender (CHECK `Female`/`Male`), the consent wording version and time, `RowVersion`; index `(CustomerId, CreatedAt)`. **No document field, ever**: documents stay per order (ADR 0020 §2).
   - `MarketingConsents` (identity PK): `CustomerId`, `Channel` (CHECK `Email`), `OptedIn`, `WordingVersion`, `RecordedAt`, `Sequence` (1, 2, … per customer and channel); unique index `(CustomerId, Channel, Sequence)`, so two parallel decisions read against the same latest record cannot both be appended (the loser re-reads: the same state is returned as is, a different one is 409). **Append-only**: the latest row per channel is the current state; rows are never changed or deleted (no setter on the type and no update or delete on the store, checked by `AppendOnlyRecordTests`).
2. **Classification:** profile and saved-traveller fields are PII (security.md). Saved travellers are **independent of order copies**: an order keeps the travellers given for it, so deleting a saved traveller never changes a booking, and the order copies keep their own retention (ADR 0020).
3. **Retention (default until Q26):** account data is kept until the customer deletes it (DELETE profile, DELETE traveller: hard deletes). Account closure goes through Help (no self-service closure): support asks the customer to delete the data on `/account`, never by hand in the database; an audited staff erasure tool is CMP-03. Consent history is kept as evidence while the customer exists.
4. **Consent:** the server holds versioned wordings (`Application/ConsentWordings.cs`: `marketing-email-2026-12-draft1`, `saved-traveller-2026-12-draft1`) and returns the text with its version. Marketing is **off by default**. An opt-in must name the current version (otherwise 409 `consent-wording-outdated`, nothing recorded) and needs a contact email on the profile (422 `contact-email-required`). **Withdrawal is always accepted**, recorded against the current wording. A request that changes nothing records nothing. Service emails are always sent and have no switch. No marketing email is sent by this change; a sender (BO-19) reads the consent through a Customers contract when it exists.
5. **Saved travellers:** at most 9 per customer, checked in the handler before an add. Two parallel adds can both pass the check and reach 10, so the list is never cut at the cap: every saved traveller the customer has stays listed and deletable. Each save re-records the consent with the current wording. Another customer's id is 404 and is never overwritten or disclosed. A parallel save of the same id is applied once more as an update, so one row results.
6. **API:** `/api/v1/customers/me/profile` (GET, PUT, DELETE), `/marketing-consent` (GET, PUT), `/travellers` (GET) and `/travellers/{travellerId}` (PUT, DELETE), all `me` (no customer id in the route), tag "Account", the customer policy, the per-customer write limit and, with the session, the CSRF header (ADR 0028). These are not idempotency-key commands: nothing here moves money or bookings, profile and consent PUTs are naturally idempotent, and the traveller PUT is an upsert by id.
7. **Audit:** every profile and saved-traveller write appends an `AuditEntry` (`customers.AuditEntries`) in the same save: actions `customer.profile.updated|erased`, `customer.saved-traveller.saved|deleted`, actor `customer:{id}`, and **field names only, never values** (for example `fields: displayName, contactEmail`). Validation problems name the field, never the value; nothing is logged.

## Consequences

**Positive**
- The customer controls their own data; bookings are unaffected by account edits.
- Consent evidence (time and wording version) exists before any marketing sender, so one can be added without migrating history.
- No new project, package or service.

**Negative / trade-offs**
- Account data has no automatic purge until Q26 is answered.
- A withdrawal sent with an old version is recorded against the current one (the withdrawal does not depend on the text).
- Clearing the contact email does not withdraw a marketing opt-in; a future sender must skip customers without an email.

**Follow-ups**
- C3: the booking form's saved-traveller picker and profile prefill.
- BO-19: the staff view of marketing consent, through a Customers contract.
- Q26–Q28: retention, approved wordings (a new version), minors as saved travellers, the External ID user flow.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| Keep account data on the identity provider (External ID attributes) | Couples our booking prefill to the tenant, which is not provisioned (CUS-11); consent evidence needs our own append-only history |
| Reuse the order traveller rows as saved travellers | Order copies have per-order retention and anonymisation (ADR 0020); a deletion by the customer must not change a booking |
| A mutable consent flag on the profile | Loses the evidence R-4 requires (each change with its time and wording) |
| Idempotency keys on account writes | Nothing moves money or bookings; an upsert by a client id gives the same safety with less machinery |
