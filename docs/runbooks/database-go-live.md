# Database updates when going live

**When:** before the first production release, and before every later release that brings a new migration.
**Owner:** whoever deploys.

## Where we are (2027-01-02)

- **There is no live database yet.** Hosting is not set up, so nothing has been applied outside local and test databases.
- **The update files are not missing.** Every migration is in Git on `main`. A migration file is only the instruction; each database changes when someone applies it there. CI applies all of them to a throwaway database on every run.
- The local test database and its test bookings are never copied to production.
- The applications never change a database at startup, on purpose: an update is a reviewed step of a release.

## The updates of #156

| Migration | Schema | What it adds |
|---|---|---|
| `AddOptionalTravellerAndInvoiceDetails` | `customers` | Optional columns: frequent flyer on `Travellers`; company, tax number, address and region on `TravellerSets` |
| `AddListedPromoCodes` | `pricing` | `PromoCodes.Listed`, false for every existing code |

Both only add columns. Without them, the new code's queries on travellers and promo codes fail.

## Also needed since audit batch 4

| Migration | Schema | What it adds |
|---|---|---|
| `AddExpiredSelectionCleanup` | `flights` | `SelectedOffers.KeptForOrder` (false for every row), an index on the expiry, the `JobLeases` table |
| `AddExpiredSelectionCleanup` | `hotels` | The same on `Selections` |

They only add. Without them, the new Api cannot store a selection, and the cleanup fails. Apply the `orders` migrations too: the cleanup asks Orders which selections are in use (ADR 0060).

## Also needed for the account features (ADR 0062)

| Migration | Schema | What it adds |
|---|---|---|
| `AddAccountLists` | `customers` | Tables `WishlistItems`, `PriceAlerts`, `SignedInDevices`, `AccountDeletionRequests`, `ReadNotices`; column `SavedTravellers.IsDefault` (false for every row) |

It only adds. Without it, **no customer can sign in**: each sign-in records its device.

## First release: apply everything

A new database needs **every** migration of all eight modules, not only these: Flights, Orders, Access, Payments, Customers, Hotels, Pricing and Notifications.

For each module:

1. Write the SQL and review it: `node tools/list-database-updates.mjs` writes one idempotent file per module to `artifacts/database-updates`, leaves the mock payment provider out, and applies nothing
2. Apply the reviewed script with the release's own database identity, **before** the new Api and Worker start.
3. Check that the schema's migration history names the module's newest migration.

## Later releases

1. Back up, or confirm that point-in-time restore is on.
2. Write the SQL of the new migrations only, `node tools/list-database-updates.mjs --since=<tag or commit of the last release>`, review and apply it as above, then deploy the Api and the Worker together.

## Do NOT

- Apply `Integrations.Payments.Mock` migrations to production (`mock-payment-provider.md`).
- Run a migration's `Down` in production: it drops the columns and the data in them.
- Put a connection string or password in Git, this file or a ticket.

## Still to do

- Choose the hosting, then add the release pipeline that runs these steps.
- Write `database-restore.md` with the first production deployment.
