using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Pricing.Application;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;

namespace TravelBooking.Modules.Pricing.Endpoints;

/// <summary>
/// Propose a pricing rule change (ADR 0038), with a ticket reference and an <c>Idempotency-Key</c> header. A creation gives
/// the scope and terms; an update the rule, the version it was read at, its (unchanged) scope and new terms; a retirement the
/// rule, its version and scope (terms are ignored). Amounts are decimal strings in the scope's currency; the markup percent
/// is a decimal string from 0 to 100.
/// </summary>
public sealed class PricingChangeRequest
{
    [Required]
    public PricingChangeAction? Kind { get; init; }

    public Guid? RuleId { get; init; }

    [Range(1, int.MaxValue)]
    public int? BaseVersion { get; init; }

    [Required]
    public PricingProduct? Product { get; init; }

    [Required]
    [RegularExpression("^[A-Z]{3}$")]
    public string? Currency { get; init; }

    [RegularExpression("^[A-Z]{3}$")]
    public string? Origin { get; init; }

    [RegularExpression("^[A-Z]{3}$")]
    public string? Destination { get; init; }

    public PricingCabin? Cabin { get; init; }

    [RegularExpression(@"^[0-9]{1,3}(\.[0-9]{1,2})?$")]
    public string? MarkupPercent { get; init; }

    [RegularExpression(@"^[0-9]{1,5}(\.[0-9]{1,4})?$")]
    public string? MarkupFixed { get; init; }

    [RegularExpression(@"^[0-9]{1,5}(\.[0-9]{1,4})?$")]
    public string? ServiceFeePerBooking { get; init; }

    [RegularExpression(@"^[0-9]{1,5}(\.[0-9]{1,4})?$")]
    public string? ServiceFeePerPassenger { get; init; }

    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>Approve (true) or reject another staff member's pricing change, with a ticket reference.</summary>
public sealed class PricingDecisionRequest
{
    [Required]
    public bool? Approve { get; init; }

    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>Why the requester withdraws their own pricing change: a ticket reference.</summary>
public sealed class PricingWithdrawalRequest
{
    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>
/// Pricing rules for staff (ADR 0038: maker-checker). Thin: the acting staff member (staff id and workforce account) comes
/// from the validated staff identity only, never from the request.
/// </summary>
internal static class AdminPricingEndpoints
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const int MaxPageSize = 100;

    // Active rules, oldest first; the cursor is the last rule's activation time (ticks) and id.
    public static async Task<Results<Ok<PricingRulePage>, ProblemHttpResult>> ListRules(
        IPricingStore store, CancellationToken cancellationToken, string? product = null, string? currency = null, string? cursor = null, int limit = 50)
    {
        PricingProduct? wanted = null;
        if (product is not null)
        {
            if (!Enum.TryParse<PricingProduct>(product, ignoreCase: false, out var parsed) || !Enum.IsDefined(parsed))
            {
                return InvalidQuery();
            }

            wanted = parsed;
        }

        if ((currency is not null && !BuildingBlocks.CurrencyCode.IsValid(currency)) || limit is < 1 or > MaxPageSize || !TryCursor(cursor, out var after))
        {
            return InvalidQuery();
        }

        var page = await store.FindRulesAsync(wanted, currency, after, limit, cancellationToken);
        var next = page.Count == limit ? Cursor(page[^1].ActiveSince, page[^1].Id) : null;
        return TypedResults.Ok(new PricingRulePage([.. page.Select(PricingRuleResponse.From)], next));
    }

    // Newest first; the cursor is the last change's time (ticks) and id.
    public static async Task<Results<Ok<PricingChangePage>, ProblemHttpResult>> ListChanges(
        IPricingStore store, CancellationToken cancellationToken, string? status = null, string? cursor = null, int limit = 50)
    {
        var wanted = PricingChangeStatus.Pending;
        if ((status is not null && (!Enum.TryParse(status, ignoreCase: false, out wanted) || !Enum.IsDefined(wanted)))
            || limit is < 1 or > MaxPageSize || !TryCursor(cursor, out var before))
        {
            return InvalidQuery();
        }

        var page = await store.FindChangesAsync(wanted, before, limit, cancellationToken);
        var next = page.Count == limit ? Cursor(page[^1].RequestedAt, page[^1].Id) : null;
        return TypedResults.Ok(new PricingChangePage([.. page.Select(PricingChangeResponse.From)], next));
    }

    // 201 when this request made the proposal; 200 when the same key and proposal were already sent (a replay).
    public static async Task<Results<Created<PricingChangeResponse>, Ok<PricingChangeResponse>, ProblemHttpResult>> Propose(
        PricingChangeRequest request, [Microsoft.AspNetCore.Mvc.FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
        ClaimsPrincipal user, HttpContext http, PricingChangeHandler handler, CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor)
        {
            return Problem(StatusCodes.Status403Forbidden, "staff-account-required", "A staff account is required.");
        }

        if (!TryParse(request.MarkupPercent, out var markupPercent) || !TryParse(request.MarkupFixed, out var markupFixed)
            || !TryParse(request.ServiceFeePerBooking, out var perBooking) || !TryParse(request.ServiceFeePerPassenger, out var perPassenger))
        {
            return Failure(PricingOutcome.Invalid);
        }

        var (outcome, change) = await handler.ProposeAsync(
            new ProposePricingChange(request.Kind switch
            {
                PricingChangeAction.Update => PricingChangeKind.Update,
                PricingChangeAction.Retire => PricingChangeKind.Retire,
                PricingChangeAction.Create => PricingChangeKind.Create,
                _ => (PricingChangeKind)(-1), // refused by the handler as invalid
            }, request.RuleId, request.BaseVersion, request.Product!.Value, request.Currency!,
                request.Origin, request.Destination, request.Cabin, markupPercent, markupFixed, perBooking,
                perPassenger, request.Reason!, idempotencyKey ?? string.Empty, actor, AuditSources.From(http)),
            cancellationToken);
        return outcome switch
        {
            PricingOutcome.Done => TypedResults.Created($"/api/admin/v1/pricing/changes/{change!.Id}", PricingChangeResponse.From(change)),
            PricingOutcome.Replayed => TypedResults.Ok(PricingChangeResponse.From(change!)),
            _ => Failure(outcome),
        };
    }

    public static async Task<Results<Ok<PricingChangeResponse>, ProblemHttpResult>> Decide(
        Guid changeId, PricingDecisionRequest request, ClaimsPrincipal user, HttpContext http, PricingChangeHandler handler, CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor)
        {
            return Problem(StatusCodes.Status403Forbidden, "staff-account-required", "A staff account is required.");
        }

        var (outcome, change) = await handler.DecideAsync(changeId, request.Approve!.Value, request.Reason!, actor, AuditSources.From(http), cancellationToken);
        return outcome is PricingOutcome.Done ? TypedResults.Ok(PricingChangeResponse.From(change!)) : Failure(outcome);
    }

    public static async Task<Results<Ok<PricingChangeResponse>, ProblemHttpResult>> Withdraw(
        Guid changeId, PricingWithdrawalRequest request, ClaimsPrincipal user, HttpContext http, PricingChangeHandler handler, CancellationToken cancellationToken)
    {
        if (Actor(user) is not { } actor)
        {
            return Problem(StatusCodes.Status403Forbidden, "staff-account-required", "A staff account is required.");
        }

        var (outcome, change) = await handler.WithdrawAsync(changeId, request.Reason!, actor, AuditSources.From(http), cancellationToken);
        return outcome is PricingOutcome.Done ? TypedResults.Ok(PricingChangeResponse.From(change!)) : Failure(outcome);
    }

    internal static PricingActor? Actor(ClaimsPrincipal user) =>
        user.StaffId() is { } staffId && user.AccountObjectId() is { Length: > 0 } objectId ? new PricingActor(staffId, objectId) : null;

    // Null stays null; anything else must be an invariant decimal (the pattern already allows ASCII digits only).
    internal static bool TryParse(string? value, out decimal? parsed)
    {
        parsed = null;
        if (value is null)
        {
            return true;
        }

        if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
        {
            return false;
        }

        parsed = amount;
        return true;
    }

    internal static string Cursor(DateTimeOffset at, Guid id) => $"{at.UtcTicks.ToString(CultureInfo.InvariantCulture)}_{id:N}";

    internal static bool TryCursor(string? cursor, out (DateTimeOffset, Guid)? position)
    {
        position = null;
        if (cursor is null)
        {
            return true;
        }

        var parts = cursor.Split('_');
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTimeOffset.MaxValue.UtcTicks || !Guid.TryParseExact(parts[1], "N", out var id))
        {
            return false;
        }

        position = (new DateTimeOffset(ticks, TimeSpan.Zero), id);
        return true;
    }

    private static ProblemHttpResult InvalidQuery() =>
        Problem(StatusCodes.Status400BadRequest, "invalid-query",
            $"product is Flight or Hotel; currency an ISO code; status Pending, Approved, Rejected, Withdrawn or Expired; limit 1 to {MaxPageSize}; the cursor as returned.");

    private static ProblemHttpResult Failure(PricingOutcome outcome) => outcome switch
    {
        PricingOutcome.NotFound => Problem(StatusCodes.Status404NotFound, "not-found", "No such pricing rule or change."),
        PricingOutcome.IdempotencyConflict => Problem(StatusCodes.Status409Conflict, "idempotency-conflict", "This idempotency key was already used for another proposal."),
        PricingOutcome.PendingExists => Problem(StatusCodes.Status409Conflict, "pricing-change-pending", "A change for this scope is already waiting for a decision."),
        PricingOutcome.RuleExists => Problem(StatusCodes.Status409Conflict, "pricing-rule-exists", "This scope already has an active rule: propose an update instead."),
        PricingOutcome.StaleProposal => Problem(StatusCodes.Status409Conflict, "stale-proposal", "The rule changed since this was proposed: propose again from its current version."),
        PricingOutcome.AlreadyDecided => Problem(StatusCodes.Status409Conflict, "already-decided", "This change was already decided."),
        PricingOutcome.Expired => Problem(StatusCodes.Status409Conflict, "request-expired", "This change waited too long to be approved: propose it again."),
        PricingOutcome.Conflict => Problem(StatusCodes.Status409Conflict, "concurrency-conflict", "It changed at the same time. Try again."),
        PricingOutcome.SelfApproval => Problem(StatusCodes.Status403Forbidden, "self-approval-not-allowed", "Nobody approves or rejects their own pricing change."),
        PricingOutcome.WithdrawalOnly => Problem(StatusCodes.Status403Forbidden, "withdrawal-only", "Only the person who proposed a change can withdraw it."),
        _ => Problem(StatusCodes.Status400BadRequest, "invalid-request",
            "Give a known scope (route airports both or neither; no route or cabin for hotels), terms within range (percent 0 to 100 with 2 decimals; "
            + "amounts 0 to 10000 in the currency's minor units; no per-passenger fee for hotels), a ticket reference and an Idempotency-Key header."),
    };

    private static ProblemHttpResult Problem(int status, string type, string title) => TypedResults.Problem(statusCode: status, type: type, title: title);
}

internal sealed record PricingTermsResponse(string MarkupPercent, string MarkupFixed, string ServiceFeePerBooking, string ServiceFeePerPassenger)
{
    public static PricingTermsResponse From(PricingRuleTerms t) => new(
        t.MarkupPercent.ToString(CultureInfo.InvariantCulture), t.MarkupFixed.ToString(CultureInfo.InvariantCulture),
        t.ServiceFeePerBooking.ToString(CultureInfo.InvariantCulture), t.ServiceFeePerPassenger.ToString(CultureInfo.InvariantCulture));
}

internal sealed record PricingRuleResponse(
    Guid RuleId, int Version, string Product, string Currency, string? Origin, string? Destination, string? Cabin, PricingTermsResponse Terms,
    DateTimeOffset ActiveSince, Guid LastChangeId)
{
    public static PricingRuleResponse From(PricingRule r) =>
        new(r.Id, r.Version, r.Product.ToString(), r.CurrencyCode, r.Origin, r.Destination, r.Cabin?.ToString(), PricingTermsResponse.From(r.Terms), r.ActiveSince, r.LastChangeId);
}

internal sealed record PricingRulePage(IReadOnlyList<PricingRuleResponse> Rules, string? NextCursor);

/// <param name="ProposedTerms">Null for a retirement.</param>
internal sealed record PricingChangeResponse(
    Guid ChangeId, string Kind, string Status, Guid? RuleId, int? BaseVersion, string Product, string Currency, string? Origin, string? Destination, string? Cabin,
    PricingTermsResponse? ProposedTerms, string Reason, string RequestedBy, DateTimeOffset RequestedAt, string? DecidedBy, DateTimeOffset? DecidedAt)
{
    public static PricingChangeResponse From(PricingChange c) => new(
        c.Id, c.Kind.ToString(), c.Status.ToString(), c.RuleId, c.BaseVersion, c.Product.ToString(), c.CurrencyCode, c.Origin, c.Destination, c.Cabin?.ToString(),
        c.ProposedTerms is { } terms ? PricingTermsResponse.From(terms) : null, c.Reason, $"staff:{c.RequestedBy}", c.RequestedAt,
        c.DecidedBy is null ? null : c.DecidedBy == "system" ? "system" : $"staff:{c.DecidedBy}", c.DecidedAt);
}

internal sealed record PricingChangePage(IReadOnlyList<PricingChangeResponse> Changes, string? NextCursor);
