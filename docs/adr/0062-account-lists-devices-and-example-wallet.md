# 0062. Wishlist, price alerts, notices, devices and an example wallet on the account

- **Status:** Accepted (2027-01-02, Claude, delegated: product owner's request of 2027-01-02)
- **Date:** 2027-01-02
- **Deciders:** Product owner (scope: "account features UI + wiring on existing data", "gateway later")
- **Related:** extends [0028](0028-customer-web-session-bff.md) (session) and [0051](0051-customer-account-data-profile-saved-travellers-marketing-consent.md) (account data); [0006](0006-payments-stripe-manual-capture.md) (cards); [0020](0020-traveller-personal-data-store-and-retention.md) (personal data). Open questions Q39 (wallet, saved cards) and Q40 (deletion). Failure scenarios F-165 to F-167.

## Context

Customers want to keep flights and rooms, watch a price, see news about their bookings, know where they are signed in, and ask for their account to be deleted. There is no payment gateway for stored money, no change feed from airlines, and no flow for changing a booking's dates.

## Decision

1. **The Customers module keeps the lists**, in its own schema: at most 50 wishlist items and 10 price alerts, which notices were read, and one deletion request. Client-made ids make a repeat harmless, and unique constraints hold one row per item, route or request.
2. **A saved price is what the customer saw, never a price to pay.** It is stored for comparison only. "Price now" is a new search by the page, and booking starts from that search, with the usual price check.
3. **Price alerts are compared when the customer opens them.** Nothing runs in the background and no email is sent, and the page says so: each check is a supplier call that costs money.
4. **Notices are made from the customer's latest 20 bookings**, not stored, so a change by staff shows at once. Only the keys that were read are stored. Airline schedule changes do not reach us yet, and that tab says so.
5. **Each sign-in is a device.** The session cookie carries a random device id, checked against the database on each request, so signing a device out ends its session at once. We keep the browser and system name only, not the address.
6. **Deleting an account is a request**, recorded with an audit entry and a warning in the log, and can be withdrawn. Nothing is deleted automatically, because bookings have legal retention.
7. **The wallet is example data in Development.** `ICustomerWallet` answers "not offered" everywhere else. "Use my wallet" at payment shows how the server would share the total, and changes nothing about the payment.
8. **Date changes, bags and meals after booking are an email** the customer's own mail program writes, naming the booking. The booking changes only through staff.

## Consequences

**Positive**
- Nothing here can charge, refund or change a booking.
- A real wallet or an alert job can replace one class without a page change.

**Negative / trade-offs**
- Every signed-in request reads one device row.
- Sessions from before this release have no device id. They keep working until they expire, but do not appear in the list.
- Opening the wishlist searches for up to three items; the others wait for a button. These count against the search limit.
- There is no staff screen for deletion requests or change requests (KI-4).

## Alternatives considered

| Option | Why not chosen |
|---|---|
| A real wallet ledger now | Stored money needs a legal answer, a gateway and its own design (Q39) |
| Alerts checked in the Worker, with emails | Supplier calls without a customer, and marketing-consent questions; can be added to the same table |
| Stored notices written by events | A second copy of what the order already says |
