namespace TravelBooking.Modules.Access.Contracts;

/// <summary>
/// The staff permissions (security rules: permission-based, e.g. <c>refunds.approve</c>), published by the Access module
/// (ADR 0002, ADR 0022). Roles are bundles of these, defined in the Access module. A module with an admin endpoint
/// requires one of these through <c>StaffIdentity.PolicyFor</c>; a new endpoint adds its permission here and to the roles
/// that may use it.
/// </summary>
public static class StaffPermissions
{
    /// <summary>Read orders, their items and timelines (operations queues).</summary>
    public const string OrdersRead = "orders.read";

    /// <summary>Settle a booking in manual review by a supplier lookup (never by someone's statement).</summary>
    public const string BookingsReviewResolve = "bookings.review.resolve";

    /// <summary>Read payment attempts, their history and the attempt-limit review list (Q10).</summary>
    public const string PaymentsRead = "payments.read";

    /// <summary>Settle a payment attempt in manual review by a provider lookup (never by someone's statement).</summary>
    public const string PaymentsReviewResolve = "payments.review.resolve";

    /// <summary>Place a legal hold on an order's personal data, or request its release (Q9, ADR 0026; on instruction from legal).</summary>
    public const string PersonalDataLegalHold = "personal-data.legal-hold";

    /// <summary>Approve or reject another staff member's request to release a legal hold (checker, ADR 0026): never one's own.</summary>
    public const string PersonalDataLegalHoldApprove = "personal-data.legal-hold.approve";

    /// <summary>Record a cancellation done at the supplier, or propose a refund (maker, ADR 0027).</summary>
    public const string RefundsRequest = "refunds.request";

    /// <summary>Approve or reject another staff member's refund (checker, ADR 0027): never one's own.</summary>
    public const string RefundsApprove = "refunds.approve";

    /// <summary>See role change requests and active role grants.</summary>
    public const string AccessGrantsRead = "access.grants.read";

    /// <summary>Request a role grant or revocation (maker).</summary>
    public const string AccessGrantsRequest = "access.grants.request";

    /// <summary>Approve or reject another staff member's request (checker): never one's own, never for one's own access.</summary>
    public const string AccessGrantsApprove = "access.grants.approve";

    /// <summary>
    /// See the staff directory (BO-1): each staff member's display name and email (PII, from sign-in) and Amadeus sign.
    /// </summary>
    public const string AccessStaffRead = "access.staff.read";

    /// <summary>
    /// Set or clear a staff member's Amadeus sign (BO-1): takes effect at once and is audited; no maker-checker, as it
    /// grants no access. Never implied by <c>access.grants.request</c>.
    /// </summary>
    public const string AccessStaffManage = "access.staff.manage";

    /// <summary>See the pricing rules and proposed changes (ADR 0038).</summary>
    public const string PricingRead = "pricing.read";

    /// <summary>Propose a pricing rule change, or withdraw one's own proposal (maker, ADR 0038).</summary>
    public const string PricingPropose = "pricing.propose";

    /// <summary>Approve or reject another staff member's pricing change (checker, ADR 0038): never one's own.</summary>
    public const string PricingApprove = "pricing.approve";

    /// <summary>See outbox messages given up on after too many attempts (ADR 0040): ids, types and errors, never their payload.</summary>
    public const string OutboxRead = "outbox.read";

    /// <summary>Re-deliver a given-up outbox message (ADR 0040): audited with a ticket reference; no maker-checker, as it creates no new intent.</summary>
    public const string OutboxReplay = "outbox.replay";

    /// <summary>
    /// Find orders and customers by their personal data (in BO-1: traveller surname). Results show our ids, never the
    /// personal data; full contact needs <c>customers.contact.reveal</c> (BO-2).
    /// </summary>
    public const string CustomersRead = "customers.read";

    public static IReadOnlyList<string> All { get; } =
    [
        OrdersRead, BookingsReviewResolve, PaymentsRead, PaymentsReviewResolve, PersonalDataLegalHold, PersonalDataLegalHoldApprove,
        RefundsRequest, RefundsApprove,
        AccessGrantsRead, AccessGrantsRequest, AccessGrantsApprove, AccessStaffRead, AccessStaffManage,
        PricingRead, PricingPropose, PricingApprove,
        OutboxRead, OutboxReplay,
        CustomersRead,
    ];
}
