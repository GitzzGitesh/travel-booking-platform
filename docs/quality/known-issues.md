# Known issues

Problems that were found and deliberately not fixed yet. Remove a row in the change that fixes it. Questions for the business are in [`../requirements/business-questions-checklist.md`](../requirements/business-questions-checklist.md).

| # | Issue | Effect | Why not fixed | What to do, and when |
|---|---|---|---|---|
| KI-1 | A flight that left earlier today is offered, and can be booked and paid (found 2027-01-01: a 07:05 departure booked at 07:26 local time) | With a real supplier, a customer could pay for a flight that has gone | Seen with the mock supplier only. Our side has no check of its own | Before the first real supplier goes live (Q6): confirm what the supplier returns, and refuse a departed flight (or one leaving within an agreed time) at search, selection and checkout |
| KI-2 | A same-day round trip can pair a return that leaves before the outbound lands (07:05 to 09:20 out, 07:05 back) | An itinerary nobody can fly | Seen with the mock supplier only. Our side has no check of its own | Same moment as KI-1: confirm the supplier never sends it, and refuse it |
| KI-3 | 74 backend tests do not run (Amadeus 27, Duffel 27, Stripe 20) | The real supplier and payment adapters are not proven against their test systems | They need sandbox credentials | Run them once credentials exist (checklist rows 2 and 4) |

## Constraints to remember

- **PDFsharp stays at 6.2.4.** From 6.5 it is licensed AGPL-3.0-only, which does not suit this product. Refuse an automatic upgrade.
- **The Api and the Worker are deployed together**, with their migrations applied first.
- **Staging and production need two values the business must give:** the document issuer (`Orders:TripDocuments:Issuer`, Q30; the hosts do not start without it) and the public address (`PUBLIC_ORIGIN`, Q32; search engines are kept out without it).
