# Runbooks

Step-by-step procedures for operational situations. A runbook is written **in the same PR** as the feature that introduces the failure mode, and is linked from the alert that fires for it.

## Planned runbooks
| Runbook | Introduced with | Alert |
|---|---|---|
| `flight-supplier-onboarding.md` (written) | Q6 preparation | Credentials or commercial approval arrive for a supplier |
| `payment-hold-release.md` (written) | Phase 3 (background money safety) | Hold not released / release request given up |
| `stripe-test-mode.md` (written) | ADR 0006 groundwork | Verifying the Stripe adapter in test mode, or running locally against Stripe |
| `mock-payment-provider.md` (written) | Shared mock payment state (ADR 0032) | Setting up a Development or Staging database; mock payments unreadable |
| `pricing-rules.md` (written) | Pricing module (ADR 0038) | Proposing, approving or retiring markup and service-fee rules and promo codes (ADR 0054); pricing unavailable (503 `try-again` on search) |
| `staff-access.md` (written) | Managed role grants (ADR 0022) | Granting or revoking staff roles (maker-checker); bootstrap and break-glass |
| `customer-sign-in.md` (written) | Customer sign-in page and federated sign-out (ADR 0052) | `CustomerSessionRefused (sign-in-failed)`, `CustomerEndSessionUnavailable`; tenant setup and Staging smoke test |
| `customer-web-seo.md` (written) | Route landing pages, `robots.txt`, `sitemap.xml` and canonical tags: setting `PUBLIC_ORIGIN` (CUS-25) | F-144, F-145; none |
| `personal-data-retention.md` (written) | Q9/Q10 batch (ADR 0020) | Purge stopped, documents unavailable, `PaymentAttemptLimitRepeated`; document key setup and rotation, legal hold |
| `booking-pending-confirmation.md` (written) | Booking orchestration (ADR 0021); booked after release (ADR 0040) | `BookingUnresolved`, `BookingMismatch`, `BookingFoundAfterFailure` |
| `outbox-dead-letters.md` (written) | Outbox dead-letter replay (ADR 0040) | An outbox message given up after 10 attempts (Orders or Payments) |
| `payment-captured-booking-failed.md` (written) | Booking orchestration (ADR 0021) | `PaymentCaptureFailed`, `PaymentCaptureNotPossible` |
| `provider-outage.md` | Phase 2/3 | Supplier degraded / circuit open |
| `webhook-backlog.md` | Phase 5 (Stripe) | Inbox lag |
| `refund-failed.md` | Refund phase | Refund `Failed` |
| `reconciliation-mismatch.md` | Phase 5 | Finance reconciliation mismatch |
| `secret-rotation.md` | Phase 1 (first deployment) | Scheduled / suspected leak |
| `database-go-live.md` (written) | Notes after #156 | Every release with a new migration, and the first one |
| `deployment-settings.md` (written) | Audit R-4 | Before the first deployment; every page answers 400, or the hosts do not start |
| `database-restore.md` | First production deployment | DR drill / incident |

## Template

```markdown
# <Title>

**Alert:** <alert name and condition>
**Severity:** <P1–P4>  **Owner:** <team/role>
**Customer impact:** <what customers experience>

## Diagnose
1. <Where to look: admin timeline, dashboard, query (read-only)>
2. <How to tell which case you are in>

## Resolve
### Case A: <…>
1. <Exact admin action or command, with required permission>
2. <Expected result and how to verify it>

### Case B: <…>

## Do NOT
- <Dangerous actions, e.g. "do not re-submit the booking to the supplier">

## Escalate
<When and to whom, with what information (order ID, trace ID, provider reference)>

## Follow-up
<Post-incident actions, customer communication>
```

## Rules for runbooks
- Actions go through audited admin features wherever possible, not direct database edits.
- Any direct data fix requires two people and is recorded in the audit log/incident record.
- Never include secrets or customer PII in a runbook.
