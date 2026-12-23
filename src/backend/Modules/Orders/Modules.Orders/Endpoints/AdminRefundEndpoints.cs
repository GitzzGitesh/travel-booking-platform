using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Access.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Endpoints;

/// <summary>
/// Open a refund case (ADR 0027). A flight cancellation names the booked item only: it is cancelled at the supplier and its
/// refund computed from what the supplier states (ADR 0037); <c>supplierReference</c> and <c>supplierRefund</c> are refused
/// for it, unless the supplier already refused and staff record its desk's cancellation. A hotel cancellation names the
/// confirmed items cancelled at the supplier, the supplier desk's reference and what the supplier refunds for them
/// (<c>supplierRefund</c>, a decimal string in the order's currency); its refund is computed by the server. A goodwill refund gives its <c>amount</c> (a decimal string). Never a card or a
/// client-computed total.
/// </summary>
public sealed class RefundCaseRequest
{
    [Required]
    public RefundCaseKind? Kind { get; init; }

    [MaxLength(9)]
    public Guid[]? ItemIds { get; init; }

    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? SupplierReference { get; init; }

    [RegularExpression(@"^\d{1,13}(\.\d{1,4})?$")]
    public string? SupplierRefund { get; init; }

    [RegularExpression(@"^\d{1,13}(\.\d{1,4})?$")]
    public string? Amount { get; init; }

    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>
/// The refund a supplier stated outside its cancellation answer (ADR 0037), as its statement gives it: a decimal string in
/// the order's currency, with the statement's reference and a ticket reference. The refund is still computed by the server.
/// </summary>
public sealed class SupplierRefundStatementRequest
{
    [Required]
    [RegularExpression(@"^\d{1,13}(\.\d{1,4})?$")]
    public string? SupplierRefund { get; init; }

    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? SupplierReference { get; init; }

    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>Approve (true) or reject another staff member's refund case, with a ticket reference.</summary>
public sealed class RefundDecisionRequest
{
    [Required]
    public bool? Approve { get; init; }

    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>Why the requester withdraws their refund case: a ticket reference.</summary>
public sealed class RefundWithdrawalRequest
{
    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>
/// Cancellations and refunds for staff (ADR 0027). Thin: the acting staff member (staff id and workforce account) comes
/// from the validated identity only, and every amount from the server.
/// </summary>
internal static class AdminRefundEndpoints
{
    // 201 when this request opened the case; 200 when the same key and request were already sent (a replay); 202 while a
    // flight's cancellation is still awaiting the supplier (ADR 0037), first time or replay: follow the case's Location.
    public static async Task<Results<Created<RefundCaseResponse>, Accepted<RefundCaseResponse>, Ok<RefundCaseResponse>, ProblemHttpResult>> Open(
        Guid orderId, RefundCaseRequest request, [Microsoft.AspNetCore.Mvc.FromHeader(Name = OrderEndpoints.IdempotencyKeyHeader)] string? idempotencyKey,
        ClaimsPrincipal user, HttpContext http, RefundCaseHandler handler, CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor)
        {
            return Problem(StatusCodes.Status403Forbidden, "staff-account-required", "A staff account is required.");
        }

        var (outcome, opened) = await handler.OpenAsync(
            new OpenRefundCase(orderId, request.Kind!.Value, request.ItemIds ?? [], request.SupplierReference, Parse(request.SupplierRefund), Parse(request.Amount),
                request.Reason!, idempotencyKey ?? string.Empty, actor, AuditSources.From(http)),
            cancellationToken);
        return outcome switch
        {
            RefundCaseOutcome.AwaitingSupplier or RefundCaseOutcome.Replayed when opened is { Status: RefundCaseStatus.AwaitingSupplier } =>
                TypedResults.Accepted($"/api/admin/v1/orders/{opened.OrderId}/refund-cases", RefundCaseResponse.From(opened)),
            RefundCaseOutcome.Done => TypedResults.Created($"/api/admin/v1/refund-cases/{opened!.Id}", RefundCaseResponse.From(opened)),
            RefundCaseOutcome.Replayed => TypedResults.Ok(RefundCaseResponse.From(opened!)),
            _ => Failure(outcome),
        };
    }

    /// <summary>What cancelling one booked item would refund now (CUS-18, ADR 0037): informational, never an amount.</summary>
    public static async Task<Results<Ok<RefundQuoteResponse>, ProblemHttpResult>> Quote(
        Guid orderId, [Microsoft.AspNetCore.Mvc.FromQuery] Guid itemId, RefundQuoteQuery query, CancellationToken cancellationToken)
    {
        var (outcome, quote) = await query.QuoteAsync(orderId, itemId, cancellationToken);
        return outcome switch
        {
            RefundQuoteOutcome.Quoted => TypedResults.Ok(RefundQuoteResponse.From(quote!)),
            RefundQuoteOutcome.NotFound => Problem(StatusCodes.Status404NotFound, "not-found", "No such order or item."),
            RefundQuoteOutcome.NotCancellable => Problem(StatusCodes.Status409Conflict, "item-not-cancellable", "Only confirmed items of this order can be cancelled."),
            RefundQuoteOutcome.CaptureInProgress => Problem(StatusCodes.Status409Conflict, "capture-in-progress", "The charge is still being taken. Try again in a few minutes."),
            RefundQuoteOutcome.ExceedsRefundable => Problem(StatusCodes.Status409Conflict, "exceeds-refundable", "Other refunds hold what can still be refunded for this order: settle them first."),
            _ => Problem(StatusCodes.Status503ServiceUnavailable, "quote-unavailable", "The supplier's quote is unavailable right now. Try again."),
        };
    }

    /// <summary>Records the refund a supplier stated for a flight it cancelled without one (ADR 0037).</summary>
    public static async Task<Results<Ok<RefundCaseResponse>, ProblemHttpResult>> StateSupplierRefund(
        Guid caseId, SupplierRefundStatementRequest request, [Microsoft.AspNetCore.Mvc.FromHeader(Name = OrderEndpoints.IdempotencyKeyHeader)] string? idempotencyKey,
        ClaimsPrincipal user, HttpContext http, RefundCaseHandler handler, CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor)
        {
            return Problem(StatusCodes.Status403Forbidden, "staff-account-required", "A staff account is required.");
        }

        var (outcome, stated) = await handler.StateSupplierRefundAsync(caseId, Parse(request.SupplierRefund)!.Value, request.SupplierReference!, request.Reason!,
            idempotencyKey ?? string.Empty, actor, AuditSources.From(http), cancellationToken);
        return outcome is RefundCaseOutcome.Done or RefundCaseOutcome.Replayed ? TypedResults.Ok(RefundCaseResponse.From(stated!)) : Failure(outcome);
    }

    public static async Task<Ok<IReadOnlyList<RefundCaseResponse>>> ForOrder(Guid orderId, IRefundCaseStore cases, CancellationToken cancellationToken) =>
        TypedResults.Ok<IReadOnlyList<RefundCaseResponse>>([.. (await cases.FindForOrderAsync(orderId, cancellationToken)).Select(RefundCaseResponse.From)]);

    public static async Task<Ok<IReadOnlyList<RefundCaseResponse>>> Pending(IRefundCaseStore cases, CancellationToken cancellationToken) =>
        TypedResults.Ok<IReadOnlyList<RefundCaseResponse>>([.. (await cases.FindPendingAsync(RefundCaseHandler.MaxPending, cancellationToken)).Select(RefundCaseResponse.From)]);

    public static Task<Results<Ok<RefundCaseResponse>, ProblemHttpResult>> Decide(
        Guid caseId, RefundDecisionRequest request, ClaimsPrincipal user, HttpContext http, RefundCaseHandler handler, CancellationToken cancellationToken) =>
        DecideAsync(caseId, request.Approve!.Value, request.Reason!, user, isChecker: true, http, handler, cancellationToken);

    public static Task<Results<Ok<RefundCaseResponse>, ProblemHttpResult>> Withdraw(
        Guid caseId, RefundWithdrawalRequest request, ClaimsPrincipal user, HttpContext http, RefundCaseHandler handler, CancellationToken cancellationToken) =>
        DecideAsync(caseId, approve: false, request.Reason!, user, isChecker: false, http, handler, cancellationToken);

    private static async Task<Results<Ok<RefundCaseResponse>, ProblemHttpResult>> DecideAsync(
        Guid caseId, bool approve, string reason, ClaimsPrincipal user, bool isChecker, HttpContext http, RefundCaseHandler handler,
        CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor || (isChecker && !user.HasPermission(StaffPermissions.RefundsApprove)))
        {
            return Problem(StatusCodes.Status403Forbidden, "staff-account-required", "A staff account is required.");
        }

        var (outcome, decided) = await handler.DecideAsync(caseId, approve, reason, actor, isChecker, AuditSources.From(http), cancellationToken);
        return outcome is RefundCaseOutcome.Done ? TypedResults.Ok(RefundCaseResponse.From(decided!)) : Failure(outcome);
    }

    private static decimal? Parse(string? value) =>
        value is null ? null : decimal.Parse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    private static RefundActor? Actor(ClaimsPrincipal user) =>
        user.StaffId() is { } staffId && user.AccountObjectId() is { Length: > 0 } account ? new RefundActor(staffId, account) : null;

    private static ProblemHttpResult Failure(RefundCaseOutcome outcome) => outcome switch
    {
        RefundCaseOutcome.NotFound => Problem(StatusCodes.Status404NotFound, "not-found", "No such order or refund case."),
        RefundCaseOutcome.IdempotencyConflict => Problem(StatusCodes.Status409Conflict, "idempotency-conflict", "This idempotency key was already used for another refund request."),
        RefundCaseOutcome.NotCaptured => Problem(StatusCodes.Status409Conflict, "not-captured", "Nothing was charged for this order: there is nothing to refund."),
        RefundCaseOutcome.ItemNotCancellable => Problem(StatusCodes.Status409Conflict, "item-not-cancellable", "Only confirmed items of this order can be cancelled."),
        RefundCaseOutcome.ExceedsRefundable => Problem(StatusCodes.Status409Conflict, "exceeds-refundable", "The amount exceeds what can still be refunded."),
        RefundCaseOutcome.SelfApproval => Problem(StatusCodes.Status403Forbidden, "self-approval-not-allowed", "Nobody approves their own refund."),
        RefundCaseOutcome.NotRequester => Problem(StatusCodes.Status403Forbidden, "withdrawal-requester-only", "Only the person who opened the case can withdraw it."),
        RefundCaseOutcome.AlreadyDecided => Problem(StatusCodes.Status409Conflict, "already-decided", "This case was already decided."),
        RefundCaseOutcome.Expired => Problem(StatusCodes.Status409Conflict, "request-expired", "This case waited too long to be approved: reject it and open a new one."),
        RefundCaseOutcome.Conflict => Problem(StatusCodes.Status409Conflict, "concurrency-conflict", "It changed at the same time. Try again."),
        RefundCaseOutcome.AwaitingSupplier => Problem(StatusCodes.Status409Conflict, "refund-awaiting-supplier", "The supplier has not settled this cancellation or its refund yet."),
        RefundCaseOutcome.CaptureInProgress => Problem(StatusCodes.Status409Conflict, "capture-in-progress", "The order's charge is still being made. Try again once it has settled."),
        RefundCaseOutcome.SupplierRefundNotAccepted => Problem(StatusCodes.Status400BadRequest, "supplier-refund-not-accepted",
            "A flight is cancelled at its supplier, which states the refund: send no supplier reference or refund."),
        RefundCaseOutcome.NotAwaitingStatement => Problem(StatusCodes.Status409Conflict, "refund-not-awaiting-statement",
            "This case is not waiting for a supplier refund to be recorded."),
        _ => Problem(StatusCodes.Status400BadRequest, "invalid-request",
            "A cancellation needs confirmed items, the supplier's reference and its refund; a goodwill refund needs an amount; both need a ticket reference and an Idempotency-Key header."),
    };

    private static ProblemHttpResult Problem(int status, string type, string title) => TypedResults.Problem(statusCode: status, type: type, title: title);
}

/// <param name="Amount">What the customer gets back, as computed by the server.</param>
internal sealed record RefundCaseResponse(
    Guid CaseId, Guid OrderId, string Kind, string Status, OrderAmountResponse Amount, string? SupplierRefund, string Fee, string? SupplierReference,
    IReadOnlyList<Guid> ItemIds, string Reason, string RequestedBy, DateTimeOffset RequestedAt, string? DecidedBy, DateTimeOffset? DecidedAt, DateTimeOffset? SettledAt)
{
    public static RefundCaseResponse From(RefundCase c) => new(
        c.Id, c.OrderId, c.Kind.ToString(), c.Status.ToString(), new OrderAmountResponse(c.AmountValue.ToString(CultureInfo.InvariantCulture), c.CurrencyCode),
        c.SupplierRefundValue?.ToString(CultureInfo.InvariantCulture), c.FeeValue.ToString(CultureInfo.InvariantCulture), c.SupplierReference,
        c.CancelledItemIds, c.Reason, $"staff:{c.RequestedBy}", c.RequestedAt, c.DecidedBy is null ? null : $"staff:{c.DecidedBy}", c.DecidedAt, c.SettledAt);
}

/// <param name="Refund">What the customer would get back, as the server computes it now; null when it is known only once the supplier cancels.</param>
/// <param name="NeverCharged">Nothing was charged: cancelling releases the payment hold.</param>
/// <param name="AtLeast">A minimum (a hotel's agreed terms).</param>
internal sealed record RefundQuoteResponse(
    Guid ItemId, string Product, string? Kind, OrderAmountResponse Paid, string? SupplierRefund, string Fee, OrderAmountResponse? Refund, bool NeverCharged, bool AtLeast,
    string Basis, DateTimeOffset QuotedAt)
{
    public static RefundQuoteResponse From(RefundQuote q) => new(
        q.ItemId, q.Product, q.Kind, Amount(q.Paid), q.SupplierRefund?.Amount.ToString(CultureInfo.InvariantCulture), q.Fee.Amount.ToString(CultureInfo.InvariantCulture),
        q.Refund is { } refund ? Amount(refund) : null, q.NeverCharged, q.AtLeast, q.Basis, q.QuotedAt);

    private static OrderAmountResponse Amount(TravelBooking.BuildingBlocks.Money money) => new(money.Amount.ToString(CultureInfo.InvariantCulture), money.Currency.Value);
}
