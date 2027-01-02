# Undelivered messages (outbox dead letters)

**Alert:** an outbox message given up after 10 attempts (`FailedAt` set on `orders.OutboxMessages` or `payments.OutboxMessages`; the Worker logs the give-up at Error with the message id); or a symptom: a release or a capture never requested, a customer notice never sent.
**Severity:** P2 (P1 when the message is a capture request: a confirmed booking is not charged)  **Owner:** operations, with engineering for the cause
**Customer impact:** the decision the message carries (charge, release, notice, purge) did not take effect. Nothing was lost: the message is kept with its last error.

Background: ADR 0007 (outbox and Worker), ADR 0040 (replay), F-80.

## Diagnose
1. In admin-web, **Undelivered messages** (permission `outbox.read`), choose **Orders** or **Payments**. Each row shows the message type, when it occurred and was given up, the attempts, the last error (an exception type, never the payload) and the order id. The API is `GET /api/admin/v1/outbox/{orders|payments}/dead-letters` (oldest first, paged by `cursor`).
2. Find the cause from the last error and the Worker logs, searched by the message id or the correlation id (never by names). Common causes:
   - the receiving module's database was unreachable for longer than the backoff (about 13 minutes in all);
   - "Unknown integration event type": a Worker older than the event's declared name (see [payment hold release](payment-hold-release.md), "After a deploy or a rollback");
   - a handler bug: escalate to engineering, and replay only after the fix is deployed.
3. Open the order (the order link) to see where it stands on its timeline.

## Resolve
1. Fix the cause first. Replaying before that only gives the message up again after another 10 attempts.
2. **Replay** the message: in admin-web select **Replay…** on its row and give a ticket reference (permission `outbox.replay`). The API is `POST /api/admin/v1/outbox/{orders|payments}/dead-letters/{messageId}/replay` with `{ "reason": "<ticket reference>" }`.
   - 202: the message is queued again from now, with its attempts reset. The Worker's `orders.outbox` or `payments.outbox` job delivers it within a minute. The audit row (`outbox.replay`, target `outbox-message:{id}`) is in the module's own `AuditEntries`, in the same transaction.
   - 409 `not-dead-lettered` (with `state` Pending or Processed): someone replayed it already, or it was delivered. Nothing changed.
   - 404: no such message in that module.
3. Verify: the message leaves the list; the order's timeline shows the effect (for a capture request, the payment is captured once by payment reconciliation).

A replay is safe: each receiving handler ignores a message it already consumed (inbox or unique constraint), and a capture is executed once under our idempotency key. There is no bulk replay: replay each message after checking it.

## Do NOT
- Do not clear `FailedAt` in the database by hand: that skips the audit. Use the replay.
- Do not delete outbox or inbox rows. The Worker deletes processed ones after 7 days and keeps the marks an undelivered message still needs, so a replay is safe at any age (ADR 0060).
- Do not capture, release or notify by hand to make up for a given-up message: replay it.

## Escalate
Engineering, with the module, the message id, its type, the last error and the correlation id. Payments webhook processing has its own give-up ("Gave up after 10 attempts" in the Payments notification handling): it is not the outbox and is not listed here (follow-up).
