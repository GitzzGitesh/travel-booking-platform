# Admin portal and back office: audit

_2027-01-02. Read-only audit of the code; nothing was changed. Each claim names its screen or file._

Short paths: **admin** = `src/frontend/projects/admin-web/src/app`, **modules** = `src/backend/Modules`, **plan** = `docs/product/back-office-plan.md`. Staff API: `src/backend/Hosts/Api/openapi.admin-v1.json`.

## Summary

- **Strong today:** booking problems, cancellations, refunds approved by a second person, markup and fee rules, promo codes, staff roles, and legal holds.
- **Missing today:** finance documents (invoices, credit notes, statements), customer pages, B2B, reports and exports, support cases, and content management.
- **Three gaps staff will feel first on a real booking:**
  1. The order screen shows **no route, flight, travel date, traveller name or contact** for a flight. Hotels show the stay, but not the guest.
  2. There is **no customer list or customer page**.
  3. There is **no export of any kind**, so the accountant gets nothing.
- **Nothing is live:** airline, hotel, payment and email all run on test substitutes. Real emails are not sent yet.

## 1. Screens: what, who, which data

Access is by permission (`modules/Access/Modules.Access.Contracts/StaffPermissions.cs`). Roles bundle permissions (`StaffRoles` in `modules/Access/Modules.Access/Application`). An Administrator has all of them. Nobody has a role by default.

| Screen (admin) | What it does | Roles besides Administrator | Data |
|---|---|---|---|
| Home and dashboard, `home/home.ts`, `home/dashboard.ts` | Count of each waiting queue, with a link | Each tile needs its list's permission | Counts only; no sales figures |
| Booking queues, `orders/order-queue.ts` | Manual review, awaiting supplier, in progress, cancelling, booked after release | Operations, Privacy, Legal, Finance | Order id, dates, statuses, booking reference |
| Find orders, `orders/order-search.ts` | By reference, ticket number, surname, created dates (up to 92 days), status, product | Same; surname needs `customers.read` (Operations) | As the queue |
| Order, `orders/order-detail.ts` | Items, price make-up, hotel stay, timeline, and the actions of section 2 | Same; each action has its own permission | See section 2 |
| Cancellation requests, `cancellations/cancellation-requests.ts` | Customers' open requests | Operations | Order, date |
| Refunds to approve, `refunds/refund-approvals.ts` | Cases waiting for a second person | Finance | Case, amount |
| Payment, `payments/payment-detail.ts` | One payment, its history and refunds; check with the provider | Operations (acts), Finance (reads) | Amounts and references, never card data |
| Payment attempt reviews, `payments/attempt-limit-reviews.ts` | Customers refused too often | Operations, Finance | Customer id, number of refusals |
| Pricing rules, `pricing/pricing-rules.ts` | Propose and approve markup and fees | Commercial (proposes), Finance (approves) | Rules and changes |
| Promo codes, `pricing/promo-codes.ts` | Propose, approve, withdraw, retire | Commercial, Finance | Codes, limits, uses |
| Undelivered messages, `operations/outbox-dead-letters.ts` | See and resend failed internal messages | Operations | Message type, error, order id |
| Legal-hold releases, `legal/legal-hold-releases.ts` | Second person's decision | Legal | Order, reason |
| Staff access, `access/staff-access.ts` | Ask for and approve roles | Administrator only | Staff, roles |
| Staff directory, `access/staff-directory.ts` | Names, emails, Amadeus sign | Administrator only | Staff details |

## 2. How a customer booking appears in admin

| Customer step | Admin screen | Shown | Not shown |
|---|---|---|---|
| Sign-in | None | — | No list of customers, sign-ins or devices |
| Search | None | — | Searches are not stored |
| Selection | Order: "Agreed price", "Price make-up" | Price and rule, once an order exists | Selections that were never ordered |
| Checkout and order | Queues, search, Order | Status, created date, customer **id** | Customer name, email, phone |
| Travellers | Search by surname only | Whether an order matches | **Names, passports, contacts are on no screen** |
| Flight details | Order: items table | Supplier, reference, tickets | **Route, flight number, dates, cabin, bags** (`AdminOrderDetail` holds order, timeline, cancellation and hotel stays only) |
| Hotel details | Order: "Hotel stay" | Hotel, dates, room, agreed terms | Guest name |
| Payment | Payment | Status, amount, provider reference, history | No list of all payments |
| PNR and ticket | Order: items table | Booking reference, ticket numbers, ticketing deadline | No void, reissue or exchange |
| Cancellation | Cancellation requests, Order | Request, who handled it, outcome | — |
| Refund | Refund panel (`orders/refund-panel.ts`), Refunds to approve, Payment | Quote, fee, who asked and decided, state | No overview of all refunds |
| Add-ons (seats, meals) | None | — | Not stored at all (ADR 0061) |
| Wallet, wishlist, alerts, deletion request | None | — | Deletion requests are only in the log (KI-4) |

**What staff actions change for the customer.** My trips and the booking page read the same order, so they change at once. Emails are in `modules/Notifications/Modules.Notifications/Application/NoticeTemplates.cs`.

| Staff action | My trips | Email |
|---|---|---|
| Check a booking with the supplier, or record an outcome | Confirmed or not booked | Booking confirmed, or not booked |
| Open a cancellation (the supplier cancels) | Cancelled, refund in progress | Booking cancelled |
| Decline a cancellation request | Says our team will make contact | Cancellation declined |
| Approve a refund | Refunded, with the amount | Refund completed, or delayed |
| Reject or withdraw a refund case | The refund entry disappears | None |
| Resolve a payment review | Payment state | Only if the booking result changes |
| Change a pricing rule or promo code | New searches and new orders only | None |
| Legal hold, staff roles | Nothing | None |

Emails are written in English only. They go to a **recording stand-in** that refuses to start in production (`modules/Notifications/Modules.Notifications/Infrastructure/RecordingEmailSender.cs`), so an email provider is needed before going live.

## 3. Pricing

Source: `modules/Pricing/Modules.Pricing/Domain/PricingRule.cs`, `PromoCode.cs`; runbook `pricing-rules.md`.

- **Markup:** a percent (0 to 100) plus a fixed amount, per passenger for flights or per stay for hotels.
- **Service fee:** per booking, plus per passenger for flights.
- **Promo codes:** percent (with a cap) or fixed amount, minimum spend, validity dates, total uses, uses per customer, and listed publicly or not.
- **Control:** one person proposes, another approves. Every change keeps its version and reason.

| Can it differ by | Markup and fee | Promo code |
|---|---|---|
| Product (flight, hotel) | Yes | Yes |
| Currency | Yes | Yes |
| Route (exact airports, one direction) | Yes | No |
| Cabin | Yes | No |
| Supplier, airline, fare family | No | No |
| Hotel, city, stars | No | No |
| Channel (web, agent, phone) | No | No |
| Agent or customer group | No | No |
| Travel dates or season | No | No (validity dates are booking dates) |

## 4. Finance

There is no Finance module: `modules` holds Access, Customers, Flights, Hotels, Notifications, Orders, Payments and Pricing only.

| Item | State | Evidence |
|---|---|---|
| Customer receipt | Partial | In the travel-document PDF, `modules/Orders/Modules.Orders/Application/TripDocuments.cs`; it can name a company and tax number and is **not a tax invoice** (ADR 0057). No staff screen shows it |
| Tax invoice, invoice numbers, VAT, stamp duty | Missing | Planned as BO-4 (plan, 2.5) |
| Credit note | Missing | Refund cases exist, without a document |
| Supplier ledger and payables | Missing | The supplier's net price is stored per item and shown on the order; the plan keeps payables in the old tool |
| Customer or agent statement | Missing | Plan: with the offline cut-over |
| Reconciliation: one payment or booking with its provider | Done | Worker jobs, and the review buttons |
| Reconciliation: bank, gateway settlement, BSP | Missing | Plan BO-15 |
| Exports | Missing | No CSV or Excel code in the backend or admin |

**Account statement columns**

| Column | Is the data there? |
|---|---|
| DATE | Yes: the order's created date. Not an invoice date |
| INVOICE NO | **No.** Nothing issues invoice numbers |
| PASSENGER NAME | Stored in Customers, shown to staff nowhere; deleted after the retention period |
| ROUTE | Stored in Flights with the selection, shown to staff nowhere |
| SERVICE TYPE | Yes: Flight or Hotel |
| AMOUNT | Yes: agreed price, captured and refunded amounts |

So the statement does not exist. Four of six columns could be filled from stored data, one (passenger) needs a privacy decision, and one (invoice number) needs the Finance module first.

## 5. Customers and CRM

| Item | State | Evidence |
|---|---|---|
| Customer list | Missing | No staff endpoint for customers; only the surname filter in `orders/order-search.ts` |
| Customer 360 | Missing | The order shows a customer id, not a link. Planned as BO-2 |
| Leads | Missing | Customers can only write, call or use WhatsApp (`help` page) |
| Quotations | Missing | Plan: P1 |
| Communications | Partial | Automatic emails only. Staff cannot see or resend them (planned BO-6); the customer can resend their documents |
| Marketing consent | Partial | The customer sets it on `/account`; staff do not see it, and nothing sends marketing |

## 6. B2B

**Nothing is built.** All of it is planned in the plan, section 2.3, and waits for the product owner's go-ahead.

| Item | State |
|---|---|
| Agent accounts, company details, documents | Planned: BO-10 |
| Credit limit and payment terms | Planned: BO-10; default is credit only, 30 days (BQ-1) |
| Agent wallet | Not planned (BQ-1 default: none). The customer wallet is a development preview (ADR 0062) |
| Agent markup | Planned later, with the agency login (BO-20) |
| Hierarchy: branches, sub-agents | Planned last (P2) |

## 7. Operations

| Item | State | Evidence |
|---|---|---|
| Schedule-change queue | Missing | F-50 in `failure-scenarios.md` is "Planned" |
| Ticketing failures | Partial | Ticket numbers and deadline on the order, filter `FulfilmentFailed` in search; **no queue or dashboard tile** |
| Support tickets | Missing | Staff type a ticket reference from another tool. Planned as BO-5 |
| Booking history | Done | Timeline on the order, with the staff name |
| Audit log | Partial | Access, Customers, Orders, Payments and Pricing write audit entries; **no screen reads them** |
| Backups | Missing | Target "TBD" in `non-functional.md`; runbook `database-restore.md` not written; depends on hosting (Q2) |
| Health | Partial | `/health` and `/health/ready` (`src/backend/Hosts/Api/ApiHealth.cs`) and telemetry; no admin screen for jobs or suppliers |
| Failed internal messages | Done | `operations/outbox-dead-letters.ts` |

## 8. Content

There is no content management. Every text change needs a developer and a release.

| Item | Where it lives | Staff can edit |
|---|---|---|
| Home offers and banners | `customer-web/src/app/home/offers.ts` | No |
| Route pages | `customer-web/src/app/home/landing-routes.ts` | No |
| Legal and help pages | `customer-web/src/app/legal`, `help` | No |
| Email templates | `NoticeTemplates.cs`, English only | No |
| Ticket, voucher and receipt layout | `TripDocuments.cs` and the PDF renderer; company details come from settings (Q30) | No |
| Coupons shown at checkout | Promo codes, "listed" | **Yes** |

## 9. Reports

**None exist.** The dashboard shows live queue counts only. There is no sales, margin, refund, tax, promo or staff report, and no export format. The promo screen shows uses per code. CSV exports are planned as BO-3.

## 10. Gap list against a standard travel back office

Effort: **S** = up to about 3 working days, **M** = 1 to 2 weeks, **L** = 3 weeks or more. These are rough estimates for a small team.

| Area | Function | State | Effort |
|---|---|---|---|
| Booking desk | Queues, search, manual review | Done | — |
| Booking desk | Cancellation with quote | Done | — |
| Booking desk | **Route, flight, dates on the order** | Missing | S |
| Booking desk | **Travellers and contact on the order** (audited) | Missing | M |
| Booking desk | Void, reissue, exchange, date change | Missing | L |
| Booking desk | Sell seats, meals, bags | Partial (shown to customers, not sold) | L |
| Booking desk | Offline or phone booking | Missing | L |
| CRM | **Customer list and customer 360** | Missing | M |
| CRM | Leads | Missing | M |
| CRM | Quotations | Missing | M |
| CRM | See and resend emails | Missing | S |
| Pricing | Markup and fee rules, two people | Done | — |
| Pricing | Promo codes | Done | — |
| Pricing | Rules by supplier, airline, channel, date | Missing | M |
| Pricing | Rules by agent | Missing | M (after B2B accounts) |
| Finance | Refunds with a second person | Done | — |
| Finance | **Tax invoices and credit notes** | Missing | L |
| Finance | **CSV export of orders, payments, refunds** | Missing | S |
| Finance | Payments and refunds list | Missing | S |
| Finance | Account statement | Missing | M (after invoices) |
| Finance | BSP, gateway and bank reconciliation | Missing | L |
| Suppliers | Flight supplier connection | Partial (adapters exist, none proven live) | L |
| Suppliers | Hotel supplier connection | Partial (test supplier only) | L |
| Suppliers | Supplier list, on/off switch, status | Missing | M |
| Suppliers | Supplier ledger and payables | Missing (stays in the old tool by plan) | L |
| B2B | Accounts, credit, statements | Missing | L |
| B2B | Agency login, agent markup, hierarchy | Missing | L |
| CMS | Offers, banners, pages | Missing | M |
| CMS | Email templates, French and Arabic | Missing | M |
| CMS | Document layouts | Missing | M |
| Reports | Sales, margin, refunds, promo use | Missing | M |
| Reports | VAT report | Missing | M (after invoices) |
| Operations | Ticketing-failure queue | Partial | S |
| Operations | Schedule-change queue | Missing | L |
| Operations | Support cases | Missing | M |
| Operations | Audit log viewer | Partial | M |
| Operations | Account-deletion queue | Missing | S |
| Operations | Backups and tested restore | Missing | M (needs hosting) |
| Operations | Health and job status screen | Partial | S |
| Administration | Roles, two people, staff directory | Done | — |

## Suggested order

1. **Small, high value:** route and dates on the order, ticketing-failure queue, CSV export, payments list, email log with resend, deletion queue.
2. **Before the first real customer:** travellers and contact on the order, customer page, support cases, tax invoices, email provider, backups.
3. **After that:** reports, content management, B2B.

## What was not checked

- The screens were read in code, not clicked through for this audit.
- Live suppliers, payment, email and hosting: none is connected.
- The old back office tool was not opened. Statements about it come from the plan.
