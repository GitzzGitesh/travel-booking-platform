# Known issues

Problems that were found and deliberately not fixed yet. Remove a row in the change that fixes it. Questions for the business are in [`../requirements/business-questions-checklist.md`](../requirements/business-questions-checklist.md).

| # | Issue | Effect | Why not fixed | What to do, and when |
|---|---|---|---|---|
| KI-3 | 74 backend tests do not run (Amadeus 27, Duffel 27, Stripe 20) | The real supplier and payment adapters are not proven against their test systems | They need sandbox credentials | Run them once credentials exist (checklist rows 2 and 4) |
| KI-4 | No staff screen lists the customers who asked for their account to be deleted (ADR 0062) | A request is seen only in the log (`AccountDeletionRequested`) | Deleting needs the audited staff tool (CMP-03) and the deadline of Q40 | Follow the `personal-data-retention.md` runbook until then; build the screen before going live |

## Constraints to remember

- **PDFsharp stays at 6.2.4.** From 6.5 it is licensed AGPL-3.0-only, which does not suit this product. Refuse an automatic upgrade.
- **The Api and the Worker are deployed together**, with their migrations applied first.
- **Staging and production need two values the business must give:** the document issuer (`Orders:TripDocuments:Issuer`, Q30; the hosts do not start without it) and the public address (`PUBLIC_ORIGIN`, Q32; search engines are kept out without it).
