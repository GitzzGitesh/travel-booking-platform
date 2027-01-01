using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Pricing.Application;
using TravelBooking.Modules.Pricing.Domain;

namespace TravelBooking.Modules.Pricing.Endpoints;

/// <summary>
/// Propose a promo code (ADR 0054), with a ticket reference and an <c>Idempotency-Key</c> header. The value is a percent
/// (0.01 to 99.99) or an amount in the currency; amounts are decimal strings. The terms never change afterwards.
/// </summary>
public sealed class PromoCodeProposalRequest
{
    [Required]
    [RegularExpression("^[A-Za-z0-9-]{4,20}$")]
    public string? Code { get; init; }

    [Required]
    [RegularExpression("^(Any|Flight|Hotel)$")]
    public string? Product { get; init; }

    [Required]
    [RegularExpression("^[A-Z]{3}$")]
    public string? Currency { get; init; }

    [Required]
    [RegularExpression("^(Percent|Fixed)$")]
    public string? Kind { get; init; }

    [Required]
    [RegularExpression(@"^[0-9]{1,5}(\.[0-9]{1,4})?$")]
    public string? Value { get; init; }

    /// <summary>The most a percent discount gives; not for a fixed amount.</summary>
    [RegularExpression(@"^[0-9]{1,5}(\.[0-9]{1,4})?$")]
    public string? MaxDiscount { get; init; }

    [RegularExpression(@"^[0-9]{1,5}(\.[0-9]{1,4})?$")]
    public string? MinimumSpend { get; init; }

    [Required]
    public DateTimeOffset? ValidFrom { get; init; }

    [Required]
    public DateTimeOffset? ValidUntil { get; init; }

    [Required]
    [Range(1, PromoCodeLimits.MaxUses)]
    public int? MaxUses { get; init; }

    [Range(1, PromoCodeLimits.MaxUses)]
    public int MaxUsesPerCustomer { get; init; } = 1;

    /// <summary>Show the code to customers in the coupon list on their booking. Off: only those told the code can use it.</summary>
    public bool Listed { get; init; }

    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

internal static class PromoCodeLimits
{
    public const int MaxUses = PromoTerms.MaxUsesLimit;
}

/// <summary>Approve (true) or reject another staff member's promo code, with a ticket reference.</summary>
public sealed class PromoCodeDecisionRequest
{
    [Required]
    public bool? Approve { get; init; }

    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>Why a promo code is withdrawn (by its proposer) or retired: a ticket reference.</summary>
public sealed class PromoCodeEndRequest
{
    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>Promo codes for staff (ADR 0054: maker-checker). Thin: the acting staff member comes from the staff identity only.</summary>
internal static class AdminPromoCodeEndpoints
{
    // Newest first, of one status or all; the cursor is the last one's time (ticks) and id.
    public static async Task<Results<Ok<PromoCodePage>, ProblemHttpResult>> List(
        IPromoCodeStore store, CancellationToken cancellationToken, string? status = null, string? cursor = null, int limit = 50)
    {
        PromoCodeStatus? wanted = null;
        if (status is not null)
        {
            if (!Enum.TryParse<PromoCodeStatus>(status, ignoreCase: false, out var parsed) || !Enum.IsDefined(parsed) || parsed.ToString() != status)
            {
                return InvalidQuery();
            }

            wanted = parsed;
        }

        if (limit is < 1 or > AdminPricingEndpoints.MaxPageSize || !AdminPricingEndpoints.TryCursor(cursor, out var before))
        {
            return InvalidQuery();
        }

        var page = await store.ListAsync(wanted, before, limit, cancellationToken);
        var next = page.Count == limit ? AdminPricingEndpoints.Cursor(page[^1].ProposedAt, page[^1].Id) : null;
        return TypedResults.Ok(new PromoCodePage([.. page.Select(PromoCodeResponse.From)], next));
    }

    public static async Task<Results<Ok<PromoCodeDetail>, ProblemHttpResult>> Get(Guid promoCodeId, IPromoCodeStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(promoCodeId, cancellationToken) is { } code
            ? TypedResults.Ok(new PromoCodeDetail(PromoCodeResponse.From(code), await store.CountRedeemedAsync(code.Id, cancellationToken), code.DecisionReason))
            : Failure(PromoCodeOutcome.NotFound);

    // 201 when this request made the proposal; 200 when the same key and proposal were already sent (a replay).
    public static async Task<Results<Created<PromoCodeResponse>, Ok<PromoCodeResponse>, ProblemHttpResult>> Propose(
        PromoCodeProposalRequest request, [Microsoft.AspNetCore.Mvc.FromHeader(Name = AdminPricingEndpoints.IdempotencyKeyHeader)] string? idempotencyKey,
        ClaimsPrincipal user, HttpContext http, PromoCodeHandler handler, CancellationToken cancellationToken)
    {
        if (AdminPricingEndpoints.Actor(user) is not { } actor)
        {
            return StaffAccountRequired();
        }

        if (!AdminPricingEndpoints.TryParse(request.Value, out var value) || !AdminPricingEndpoints.TryParse(request.MaxDiscount, out var maxDiscount)
            || !AdminPricingEndpoints.TryParse(request.MinimumSpend, out var minimumSpend))
        {
            return Failure(PromoCodeOutcome.Invalid);
        }

        var (outcome, code) = await handler.ProposeAsync(
            new ProposePromoCode(request.Code!, Enum.Parse<PromoProduct>(request.Product!), request.Currency!, Enum.Parse<PromoDiscountKind>(request.Kind!),
                value!.Value, maxDiscount, minimumSpend, request.ValidFrom!.Value, request.ValidUntil!.Value, request.MaxUses!.Value, request.MaxUsesPerCustomer,
                request.Reason!, idempotencyKey ?? string.Empty, actor, AuditSources.From(http), request.Listed),
            cancellationToken);
        return outcome switch
        {
            PromoCodeOutcome.Done => TypedResults.Created($"/api/admin/v1/pricing/promo-codes/{code!.Id}", PromoCodeResponse.From(code)),
            PromoCodeOutcome.Replayed => TypedResults.Ok(PromoCodeResponse.From(code!)),
            _ => Failure(outcome),
        };
    }

    public static async Task<Results<Ok<PromoCodeResponse>, ProblemHttpResult>> Decide(
        Guid promoCodeId, PromoCodeDecisionRequest request, ClaimsPrincipal user, HttpContext http, PromoCodeHandler handler, CancellationToken cancellationToken) =>
        AdminPricingEndpoints.Actor(user) is { } actor
            ? Answer(await handler.DecideAsync(promoCodeId, request.Approve!.Value, request.Reason!, actor, AuditSources.From(http), cancellationToken))
            : StaffAccountRequired();

    public static async Task<Results<Ok<PromoCodeResponse>, ProblemHttpResult>> Withdraw(
        Guid promoCodeId, PromoCodeEndRequest request, ClaimsPrincipal user, HttpContext http, PromoCodeHandler handler, CancellationToken cancellationToken) =>
        AdminPricingEndpoints.Actor(user) is { } actor
            ? Answer(await handler.WithdrawAsync(promoCodeId, request.Reason!, actor, AuditSources.From(http), cancellationToken))
            : StaffAccountRequired();

    public static async Task<Results<Ok<PromoCodeResponse>, ProblemHttpResult>> Retire(
        Guid promoCodeId, PromoCodeEndRequest request, ClaimsPrincipal user, HttpContext http, PromoCodeHandler handler, CancellationToken cancellationToken) =>
        AdminPricingEndpoints.Actor(user) is { } actor
            ? Answer(await handler.RetireAsync(promoCodeId, request.Reason!, actor, AuditSources.From(http), cancellationToken))
            : StaffAccountRequired();

    private static Results<Ok<PromoCodeResponse>, ProblemHttpResult> Answer((PromoCodeOutcome Outcome, PromoCode? Code) result) =>
        result.Outcome is PromoCodeOutcome.Done ? TypedResults.Ok(PromoCodeResponse.From(result.Code!)) : Failure(result.Outcome);

    private static ProblemHttpResult StaffAccountRequired() =>
        Problem(StatusCodes.Status403Forbidden, "staff-account-required", "A staff account is required.");

    private static ProblemHttpResult InvalidQuery() =>
        Problem(StatusCodes.Status400BadRequest, "invalid-query",
            $"status is Proposed, Active, Rejected, Withdrawn, Lapsed or Retired; limit 1 to {AdminPricingEndpoints.MaxPageSize}; the cursor as returned.");

    private static ProblemHttpResult Failure(PromoCodeOutcome outcome) => outcome switch
    {
        PromoCodeOutcome.NotFound => Problem(StatusCodes.Status404NotFound, "not-found", "No such promo code."),
        PromoCodeOutcome.IdempotencyConflict => Problem(StatusCodes.Status409Conflict, "idempotency-conflict", "This idempotency key was already used for another proposal."),
        PromoCodeOutcome.Exists => Problem(StatusCodes.Status409Conflict, "promo-code-exists", "This code is already proposed or active. Retire it first, or choose another."),
        PromoCodeOutcome.IllegalState => Problem(StatusCodes.Status409Conflict, "already-decided", "This promo code is no longer in a state that allows this."),
        PromoCodeOutcome.Expired => Problem(StatusCodes.Status409Conflict, "request-expired", "This promo code waited too long to be approved: propose it again."),
        PromoCodeOutcome.Conflict => Problem(StatusCodes.Status409Conflict, "concurrency-conflict", "It changed at the same time. Try again."),
        PromoCodeOutcome.SelfApproval => Problem(StatusCodes.Status403Forbidden, "self-approval-not-allowed", "Nobody approves or rejects their own promo code."),
        PromoCodeOutcome.WithdrawalOnly => Problem(StatusCodes.Status403Forbidden, "withdrawal-only", "Only the person who proposed a promo code can withdraw it."),
        _ => Problem(StatusCodes.Status400BadRequest, "invalid-request",
            "Give a code of 4 to 20 letters, digits or hyphens; a percent from 0.01 to 99.99, or an amount up to 10000 in the currency's minor units; a maximum discount "
            + "for a percent only; dates that end in the future, after they start; at most as many uses per customer as in total; a ticket reference and an Idempotency-Key header."),
    };

    private static ProblemHttpResult Problem(int status, string type, string title) => TypedResults.Problem(statusCode: status, type: type, title: title);
}

/// <param name="UsesHeld">Uses reserved by orders not settled yet, plus redeemed ones.</param>
internal sealed record PromoCodeResponse(
    Guid PromoCodeId, string Code, string Status, string Product, string Currency, string Kind, string Value, string? MaxDiscount, string? MinimumSpend,
    DateTimeOffset ValidFrom, DateTimeOffset ValidUntil, int MaxUses, int MaxUsesPerCustomer, int UsesHeld, string Reason, string ProposedBy, DateTimeOffset ProposedAt,
    string? DecidedBy, DateTimeOffset? DecidedAt, string? RetiredBy, DateTimeOffset? RetiredAt)
{
    /// <summary>Customers see it in the coupon list on their booking.</summary>
    public bool Listed { get; init; }

    public static PromoCodeResponse From(PromoCode c) => new(
        c.Id, c.Code, c.Status.ToString(), c.Product.ToString(), c.CurrencyCode, c.Kind.ToString(), Text(c.Value)!, Text(c.MaxDiscount), Text(c.MinimumSpend),
        c.ValidFrom, c.ValidUntil, c.MaxUses, c.MaxUsesPerCustomer, c.UsesHeld, c.Reason, Staff(c.ProposedBy)!, c.ProposedAt, Staff(c.DecidedBy), c.DecidedAt,
        Staff(c.RetiredBy), c.RetiredAt)
    {
        Listed = c.Listed,
    };

    private static string? Text(decimal? amount) => amount?.ToString("0.00##", CultureInfo.InvariantCulture);

    private static string? Staff(string? id) => id is null or "system" ? id : $"staff:{id}";
}

internal sealed record PromoCodeDetail(PromoCodeResponse PromoCode, int UsesRedeemed, string? DecisionReason);

internal sealed record PromoCodePage(IReadOnlyList<PromoCodeResponse> PromoCodes, string? NextCursor);
