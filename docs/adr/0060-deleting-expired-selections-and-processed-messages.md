# 0060. Deleting expired selections and processed messages

- **Status:** Accepted (2027-01-02; the 7 days were decided by the product owner)
- **Date:** 2027-01-02
- **Deciders:** Product owner (audit batch 4, Q37), Claude (delegated details)
- **Related:** [0002](0002-modular-monolith-and-module-boundaries.md) (module boundaries), [0007](0007-async-processing-worker-and-outbox.md) (outbox, inbox, jobs), `AUDIT_REPORT.md` P-3, S-7; failure scenario F-83.

## Context

Every selected offer is stored, anonymous visitors' included, and nothing deleted the expired ones. Outbox and inbox rows stayed for ever too. Deleting has two dangers: an order keeps only its selection's id and reads the trip from that row, and an inbox row is what stops a replayed message from acting twice, on payments and refunds too.

## Decision

1. **Retention is 7 days** (`RowRetention`): after a selection's offer expired, and after a message was processed.
2. **Hourly jobs in the Worker,** 200 rows a statement, each under its module's lease and the usual 2-minute budget; the rest waits for the next run.
3. **Selections an order uses are never deleted,** whatever the order's state. Flights and Hotels ask Orders through a new query contract, `IOrderedSelections`, and store the answer on the row (`KeptForOrder`), so it is asked once. If Orders cannot answer, nothing is deleted. The delete checks the expiry again, so a selection renewed meanwhile stays.
4. **Outbox:** only processed rows go. Pending and given-up messages stay, however old.
5. **Inbox:** a row goes only when no outbox still holds its message unprocessed, because staff may replay a given-up message at any age (ADR 0040). Each outbox answers for itself (`IUnfinishedMessages`), so no module reads another's tables.
6. **The fare strip** (ADR 0056, point 7) is no longer limited together with searches: its supplier answers are kept for 5 minutes, and it has a limit of its own.
7. Timeline and audit rows stay append-only. Only outbox and inbox rows gain this exception to the database rules.

## Consequences

- One migration each for Flights and Hotels: a column, a filtered index and the job lease table. They must be applied before the new Worker starts.
- Flights and Hotels now reference `Orders.Contracts`. Orders already referenced theirs; contracts reference no module, so there is no cycle.
- A new module that publishes events must register its outbox with `AddOutboxDispatcher`, or the inbox cleanup would not know about it. An architecture test counts them.
- After 7 days a link to an unordered selection answers 404 instead of "expired".
- The message tables get no extra index: with 7 days of rows, an hourly scan is cheap. Add one if that changes.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| Orders marks the selection when it is ordered | A second write in checkout that can fail after the order is saved |
| Ask Orders for every expired row on every run | Ordered rows stay for ever, so each run would take longer than the last |
| Delete inbox rows by age alone | A message replayed after 7 days could act twice |
| One job for all modules | It would read and delete in other modules' schemas |
