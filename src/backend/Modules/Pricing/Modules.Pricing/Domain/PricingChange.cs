using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Pricing.Domain;

internal enum PricingChangeKind
{
    Create,
    Update,
    Retire,
}

internal enum PricingChangeStatus
{
    Pending,
    Approved,
    Rejected,
    Withdrawn,
    Expired,
}

/// <summary>
/// A proposed change to the pricing rules (ADR 0038: maker-checker, modelled on the Access module's role change requests).
/// One staff member proposes it with a ticket reason; a different one approves or rejects it; only its requester withdraws
/// it. Only an approval changes a rule, applied by <see cref="Approve"/> and saved with it. One pending
/// change per scope (a unique index); a pending change past <see cref="ApprovalWindow"/> is expired by the system when a new
/// proposal for its scope arrives.
/// </summary>
internal sealed class PricingChange
{
    public const int MaxKeyLength = 100;

    /// <summary>A proposal older than this cannot be approved (it can still be rejected or withdrawn).</summary>
    public static readonly TimeSpan ApprovalWindow = TimeSpan.FromDays(7);

    private PricingChange()
    {
    }

    public Guid Id { get; private set; }

    public PricingChangeKind Kind { get; private set; }

    public PricingProduct Product { get; private set; }

    public string CurrencyCode { get; private set; } = string.Empty;

    public string? Origin { get; private set; }

    public string? Destination { get; private set; }

    public PricingCabin? Cabin { get; private set; }

    // The proposed terms: null for a retirement.
    public decimal? MarkupPercent { get; private set; }

    public decimal? MarkupFixed { get; private set; }

    public decimal? ServiceFeePerBooking { get; private set; }

    public decimal? ServiceFeePerPassenger { get; private set; }

    /// <summary>The rule an update or retirement changes, and the version it was proposed from; null for a creation.</summary>
    public Guid? RuleId { get; private set; }

    public int? BaseVersion { get; private set; }

    public PricingChangeStatus Status { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public string RequestedBy { get; private set; } = string.Empty;

    /// <summary>The requester's own workforce account: maker-checker compares staff id and account.</summary>
    public string RequestedByObjectId { get; private set; } = string.Empty;

    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>The requester's idempotency key: unique per requester, so a repeated proposal returns this change.</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    /// <summary>What was proposed under the key: the same key with another proposal is refused.</summary>
    public string RequestFingerprint { get; private set; } = string.Empty;

    public string? DecidedBy { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public string? DecisionReason { get; private set; }

    /// <summary>Incremented by every change, so the rowversion check always runs.</summary>
    public int Revision { get; private set; }

    public PricingRuleScope Scope => new(Product, new CurrencyCode(CurrencyCode), Origin, Destination, Cabin);

    public PricingRuleTerms? ProposedTerms => MarkupPercent is { } percent
        ? new(percent, MarkupFixed!.Value, ServiceFeePerBooking!.Value, ServiceFeePerPassenger!.Value)
        : null;

    /// <summary>A creation (no rule, terms), an update (rule, base version, terms) or a retirement (rule, base version, no terms).</summary>
    public static PricingChange Propose(
        PricingChangeKind kind, PricingRuleScope scope, PricingRuleTerms? terms, Guid? ruleId, int? baseVersion, string reason,
        string requestedBy, string requestedByObjectId, string idempotencyKey, string fingerprint, DateTimeOffset at)
    {
        var shapeIsValid = kind switch
        {
            PricingChangeKind.Create => terms is not null && ruleId is null && baseVersion is null,
            PricingChangeKind.Update => terms is not null && ruleId is not null && baseVersion is >= 1,
            PricingChangeKind.Retire => terms is null && ruleId is not null && baseVersion is >= 1,
            _ => false,
        };
        if (!shapeIsValid)
        {
            throw new ArgumentException("A creation has terms only; an update has a rule, its version and terms; a retirement a rule and its version.");
        }

        return new()
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            Product = scope.Product,
            CurrencyCode = scope.Currency.Value,
            Origin = scope.Origin,
            Destination = scope.Destination,
            Cabin = scope.Cabin,
            MarkupPercent = terms?.MarkupPercent,
            MarkupFixed = terms?.MarkupFixed,
            ServiceFeePerBooking = terms?.ServiceFeePerBooking,
            ServiceFeePerPassenger = terms?.ServiceFeePerPassenger,
            RuleId = ruleId,
            BaseVersion = baseVersion,
            Status = PricingChangeStatus.Pending,
            Reason = reason,
            RequestedBy = requestedBy,
            RequestedByObjectId = requestedByObjectId,
            RequestedAt = at,
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = fingerprint,
        };
    }

    public bool IsPastApprovalWindow(DateTimeOffset at) => at - RequestedAt > ApprovalWindow;

    /// <summary>
    /// A different staff member (by staff id and by workforce account) approves, within <see cref="ApprovalWindow"/>, and the
    /// change is applied at once (the handler saves both together): a creation returns the new rule (refused if
    /// <paramref name="activeForScope"/> exists); an update or retirement changes <paramref name="rule"/>, which must be this
    /// change's rule, still active and still at <see cref="BaseVersion"/>. A refusal changes nothing.
    /// </summary>
    public Result<PricingRule, PricingError> Approve(string staffId, string objectId, string reason, DateTimeOffset at, PricingRule? rule, PricingRule? activeForScope)
    {
        PricingError? refused = Status is not PricingChangeStatus.Pending ? PricingError.AlreadyDecided
            : IsRequester(staffId, objectId) ? PricingError.SelfApproval
            : IsPastApprovalWindow(at) ? PricingError.Expired
            : Kind is PricingChangeKind.Create ? (activeForScope is not null ? PricingError.RuleExists : null)
            : rule is null || rule.Id != RuleId || !rule.IsActive || rule.Version != BaseVersion ? PricingError.StaleProposal
            : null;
        if (refused is { } error)
        {
            return Result<PricingRule, PricingError>.Failure(error);
        }

        Decide(PricingChangeStatus.Approved, staffId, reason, at);
        switch (Kind)
        {
            case PricingChangeKind.Create:
                return Result<PricingRule, PricingError>.Success(PricingRule.Create(Scope, ProposedTerms!, Id, at));
            case PricingChangeKind.Update:
                rule!.Update(ProposedTerms!, Id);
                return Result<PricingRule, PricingError>.Success(rule);
            default:
                rule!.Retire(Id, at);
                return Result<PricingRule, PricingError>.Success(rule);
        }
    }

    /// <summary>An approver who is not the requester rejects (the requester withdraws instead).</summary>
    public Result<PricingChangeStatus, PricingError> Reject(string staffId, string objectId, string reason, DateTimeOffset at)
    {
        if (Status is not PricingChangeStatus.Pending)
        {
            return Failure(PricingError.AlreadyDecided);
        }

        return IsRequester(staffId, objectId) ? Failure(PricingError.SelfApproval) : Decide(PricingChangeStatus.Rejected, staffId, reason, at);
    }

    /// <summary>Only the requester (by staff id) withdraws their own proposal.</summary>
    public Result<PricingChangeStatus, PricingError> Withdraw(string staffId, string reason, DateTimeOffset at)
    {
        if (Status is not PricingChangeStatus.Pending)
        {
            return Failure(PricingError.AlreadyDecided);
        }

        return string.Equals(staffId, RequestedBy, StringComparison.Ordinal)
            ? Decide(PricingChangeStatus.Withdrawn, staffId, reason, at)
            : Failure(PricingError.WithdrawalOnly);
    }

    /// <summary>The system expires a pending proposal past its approval window (when a new one for its scope arrives).</summary>
    public Result<PricingChangeStatus, PricingError> Expire(DateTimeOffset at)
    {
        if (Status is not PricingChangeStatus.Pending)
        {
            return Failure(PricingError.AlreadyDecided);
        }

        return IsPastApprovalWindow(at) ? Decide(PricingChangeStatus.Expired, "system", "approval window passed", at) : Failure(PricingError.AlreadyDecided);
    }

    private bool IsRequester(string staffId, string objectId) =>
        string.Equals(staffId, RequestedBy, StringComparison.Ordinal) || string.Equals(objectId, RequestedByObjectId, StringComparison.OrdinalIgnoreCase);

    private Result<PricingChangeStatus, PricingError> Decide(PricingChangeStatus status, string staffId, string reason, DateTimeOffset at)
    {
        Status = status;
        DecidedBy = staffId;
        DecidedAt = at;
        DecisionReason = reason;
        Revision++;
        return Result<PricingChangeStatus, PricingError>.Success(status);
    }

    private static Result<PricingChangeStatus, PricingError> Failure(PricingError error) => Result<PricingChangeStatus, PricingError>.Failure(error);
}
