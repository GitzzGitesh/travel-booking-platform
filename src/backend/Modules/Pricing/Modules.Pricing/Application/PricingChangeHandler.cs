using System.Globalization;
using Microsoft.Extensions.Logging;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;

namespace TravelBooking.Modules.Pricing.Application;

internal interface IPricingStore
{
    /// <summary>Read-only: the active rules of these products and currencies (one indexed read, for a whole search result).</summary>
    Task<IReadOnlyList<PricingRule>> FindActiveRulesAsync(IReadOnlyCollection<PricingProduct> products, IReadOnlyCollection<string> currencies, CancellationToken cancellationToken);

    /// <summary>Read-only, active rules oldest first; <paramref name="after"/> is the cursor (the last rule's activation time and id).</summary>
    Task<IReadOnlyList<PricingRule>> FindRulesAsync(
        PricingProduct? product, string? currency, (DateTimeOffset ActiveSince, Guid Id)? after, int limit, CancellationToken cancellationToken);

    /// <summary>Tracked, for a change.</summary>
    Task<PricingRule?> FindRuleAsync(Guid ruleId, CancellationToken cancellationToken);

    /// <summary>Tracked: the scope's active rule, if any.</summary>
    Task<PricingRule?> FindActiveRuleAsync(PricingRuleScope scope, CancellationToken cancellationToken);

    /// <summary>Tracked, for a decision.</summary>
    Task<PricingChange?> FindChangeAsync(Guid changeId, CancellationToken cancellationToken);

    /// <summary>Tracked: the scope's pending change, if any.</summary>
    Task<PricingChange?> FindPendingChangeAsync(PricingRuleScope scope, CancellationToken cancellationToken);

    /// <summary>Read-only: the change this requester proposed under this idempotency key.</summary>
    Task<PricingChange?> FindChangeByKeyAsync(string staffId, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>Read-only, newest first; <paramref name="before"/> is the cursor (the last change's time and id).</summary>
    Task<IReadOnlyList<PricingChange>> FindChangesAsync(
        PricingChangeStatus status, (DateTimeOffset RequestedAt, Guid Id)? before, int limit, CancellationToken cancellationToken);

    void Add(PricingRule rule);

    void Add(PricingChange change);

    void Audit(AuditEntry entry);

    /// <summary>Saves; false on a concurrent change or a unique-constraint conflict (one active rule and one pending change per scope, one change per key).</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}

/// <summary>The staff member acting: our staff id and their own workforce account (for the maker-checker rules).</summary>
internal sealed record PricingActor(string StaffId, string ObjectId)
{
    public string Audited => $"staff:{StaffId}";

    public bool IsValid => StaffId is { Length: > 0 and <= 64 } && ObjectId is { Length: > 0 and <= 128 };
}

/// <summary>A proposal as it arrives (amounts as decimals; the endpoint parses the strings). Terms are ignored for a retirement.</summary>
internal sealed record ProposePricingChange(
    PricingChangeKind Kind, Guid? RuleId, int? BaseVersion, PricingProduct Product, string Currency, string? Origin, string? Destination, PricingCabin? Cabin,
    decimal? MarkupPercent, decimal? MarkupFixed, decimal? ServiceFeePerBooking, decimal? ServiceFeePerPassenger, string Reason, string IdempotencyKey,
    PricingActor Actor, AuditSource Source);

internal enum PricingOutcome
{
    Done,

    /// <summary>The same key and proposal again: the change it made (nothing new).</summary>
    Replayed,

    /// <summary>The same key for another proposal: refused.</summary>
    IdempotencyConflict,
    Invalid,
    NotFound,

    /// <summary>A change for this scope is already waiting for a decision.</summary>
    PendingExists,
    RuleExists,
    StaleProposal,
    SelfApproval,
    WithdrawalOnly,
    AlreadyDecided,
    Expired,

    /// <summary>Changed at the same time: nothing was saved; try again.</summary>
    Conflict,
}

/// <summary>
/// Pricing rule changes with maker-checker (ADR 0038; security rules: markup changes are high-risk). A proposal names the
/// scope, the terms and a ticket reason, under an idempotency key; a different staff member approves or rejects it, and only
/// its requester withdraws it. Only an approval changes a rule, in the same save. Every step is audited in the Pricing
/// schema in that save; maker-checker refusals are security events.
/// </summary>
internal sealed partial class PricingChangeHandler(IPricingStore store, TimeProvider timeProvider, ILogger<PricingChangeHandler> logger)
{
    public const string ProposeAction = "pricing.change.propose";
    public const string ApproveAction = "pricing.change.approve";
    public const string RejectAction = "pricing.change.reject";
    public const string WithdrawAction = "pricing.change.withdraw";
    public const string ExpireAction = "pricing.change.expire";

    public async Task<(PricingOutcome Outcome, PricingChange? Change)> ProposeAsync(ProposePricingChange command, CancellationToken cancellationToken)
    {
        if (!IsValidCommand(command)
            || PricingRuleScope.Create(command.Product, command.Currency, command.Origin, command.Destination, command.Cabin) is not { IsSuccess: true } scopeResult)
        {
            return (PricingOutcome.Invalid, null);
        }

        var scope = scopeResult.Value;
        PricingRuleTerms? terms = null;
        if (command.Kind is not PricingChangeKind.Retire)
        {
            if (command is not { MarkupPercent: { } percent, MarkupFixed: { } fixedMarkup, ServiceFeePerBooking: { } perBooking, ServiceFeePerPassenger: { } perPassenger }
                || PricingRuleTerms.Create(scope, percent, fixedMarkup, perBooking, perPassenger) is not { IsSuccess: true } termsResult)
            {
                return (PricingOutcome.Invalid, null);
            }

            terms = termsResult.Value;
        }

        var fingerprint = Fingerprint(command.Kind, scope, terms, command.RuleId, command.BaseVersion);

        // Idempotency (non-negotiable 4): the same key and proposal returns the change it made; another proposal is refused.
        if (await ReplayAsync(command, fingerprint, cancellationToken) is { } replay)
        {
            return replay;
        }

        var active = await store.FindActiveRuleAsync(scope, cancellationToken);
        PricingRule? before = null;
        if (command.Kind is PricingChangeKind.Create)
        {
            if (active is not null)
            {
                return (PricingOutcome.RuleExists, null);
            }
        }
        else
        {
            if (await store.FindRuleAsync(command.RuleId!.Value, cancellationToken) is not { } rule)
            {
                return (PricingOutcome.NotFound, null);
            }

            if (rule.Scope != scope)
            {
                return (PricingOutcome.Invalid, null); // the scope of a rule never changes: retire it and create another
            }

            if (!rule.IsActive || rule.Version != command.BaseVersion)
            {
                return (PricingOutcome.StaleProposal, null);
            }

            before = rule;
        }

        var now = timeProvider.GetUtcNow();
        if (await store.FindPendingChangeAsync(scope, cancellationToken) is { } pending)
        {
            // A pending change blocks its scope until decided; past its approval window, the system expires it now.
            if (!pending.Expire(now).IsSuccess)
            {
                return (PricingOutcome.PendingExists, pending);
            }

            store.Audit(AuditEntry.For(command.Source, now, "system", ExpireAction, Target(pending), nameof(PricingChangeStatus.Pending),
                $"{pending.Status}: {pending.Kind} {pending.Scope}"));
        }

        var change = PricingChange.Propose(command.Kind, scope, terms, command.RuleId, command.BaseVersion, command.Reason,
            command.Actor.StaffId, command.Actor.ObjectId, command.IdempotencyKey, fingerprint, now);
        store.Add(change);
        store.Audit(AuditEntry.For(command.Source, now, command.Actor.Audited, ProposeAction, Target(change),
            Summary(before), $"{change.Kind} {scope}: {(terms is null ? "retired" : terms.ToString())}; {command.Reason}"));
        if (await store.TrySaveAsync(cancellationToken))
        {
            return (PricingOutcome.Done, change);
        }

        // A parallel request won: the same key (a replay or a conflict), or another proposal for this scope.
        return await ReplayAsync(command, fingerprint, cancellationToken) ?? (PricingOutcome.PendingExists, null);
    }

    public async Task<(PricingOutcome Outcome, PricingChange? Change)> DecideAsync(
        Guid changeId, bool approve, string reason, PricingActor decider, AuditSource source, CancellationToken cancellationToken)
    {
        if (!AuditReasons.IsValid(reason) || !decider.IsValid)
        {
            return (PricingOutcome.Invalid, null);
        }

        if (await store.FindChangeAsync(changeId, cancellationToken) is not { } change)
        {
            return (PricingOutcome.NotFound, null);
        }

        var now = timeProvider.GetUtcNow();
        string? before = null;
        string after;
        if (approve)
        {
            var rule = change.RuleId is { } ruleId ? await store.FindRuleAsync(ruleId, cancellationToken) : null;
            var active = change.Kind is PricingChangeKind.Create && change.Status is PricingChangeStatus.Pending
                ? await store.FindActiveRuleAsync(change.Scope, cancellationToken)
                : null;
            before = Summary(rule);
            var approved = change.Approve(decider.StaffId, decider.ObjectId, reason, now, rule, active);
            if (!approved.IsSuccess)
            {
                return (Refused(approved.Error, decider, change), change);
            }

            if (change.Kind is PricingChangeKind.Create)
            {
                store.Add(approved.Value);
            }

            after = $"{change.Status}: {change.Kind} {change.Scope} rule:{approved.Value.Id} v{approved.Value.Version}: "
                + $"{(approved.Value.IsActive ? approved.Value.Terms.ToString() : "retired")}; {reason}";
        }
        else
        {
            var rejected = change.Reject(decider.StaffId, decider.ObjectId, reason, now);
            if (!rejected.IsSuccess)
            {
                return (Refused(rejected.Error, decider, change), change);
            }

            before = nameof(PricingChangeStatus.Pending);
            after = $"{change.Status}: {change.Kind} {change.Scope}; {reason}";
        }

        store.Audit(AuditEntry.For(source, now, decider.Audited, approve ? ApproveAction : RejectAction, Target(change), before, after));
        return await store.TrySaveAsync(cancellationToken) ? (PricingOutcome.Done, change) : (PricingOutcome.Conflict, null);
    }

    public async Task<(PricingOutcome Outcome, PricingChange? Change)> WithdrawAsync(
        Guid changeId, string reason, PricingActor requester, AuditSource source, CancellationToken cancellationToken)
    {
        if (!AuditReasons.IsValid(reason) || !requester.IsValid)
        {
            return (PricingOutcome.Invalid, null);
        }

        if (await store.FindChangeAsync(changeId, cancellationToken) is not { } change)
        {
            return (PricingOutcome.NotFound, null);
        }

        var now = timeProvider.GetUtcNow();
        var withdrawn = change.Withdraw(requester.StaffId, reason, now);
        if (!withdrawn.IsSuccess)
        {
            return (Refused(withdrawn.Error, requester, change), change);
        }

        store.Audit(AuditEntry.For(source, now, requester.Audited, WithdrawAction, Target(change), nameof(PricingChangeStatus.Pending),
            $"{change.Status}: {change.Kind} {change.Scope}; {reason}"));
        return await store.TrySaveAsync(cancellationToken) ? (PricingOutcome.Done, change) : (PricingOutcome.Conflict, null);
    }

    private PricingOutcome Refused(PricingError error, PricingActor actor, PricingChange change)
    {
        if (error is PricingError.SelfApproval or PricingError.WithdrawalOnly)
        {
            LogRefused(logger, actor.StaffId, error.ToString(), change.Id); // a maker-checker refusal is a security event
        }

        return error switch
        {
            PricingError.SelfApproval => PricingOutcome.SelfApproval,
            PricingError.WithdrawalOnly => PricingOutcome.WithdrawalOnly,
            PricingError.Expired => PricingOutcome.Expired,
            PricingError.RuleExists => PricingOutcome.RuleExists,
            PricingError.StaleProposal => PricingOutcome.StaleProposal,
            PricingError.InvalidTerms => PricingOutcome.Invalid,
            _ => PricingOutcome.AlreadyDecided,
        };
    }

    private async Task<(PricingOutcome, PricingChange?)?> ReplayAsync(ProposePricingChange command, string fingerprint, CancellationToken cancellationToken) =>
        await store.FindChangeByKeyAsync(command.Actor.StaffId, command.IdempotencyKey, cancellationToken) is { } existing
            ? (existing.RequestFingerprint == fingerprint ? PricingOutcome.Replayed : PricingOutcome.IdempotencyConflict, existing)
            : null;

    private static bool IsValidCommand(ProposePricingChange command) =>
        Enum.IsDefined(command.Kind) && AuditReasons.IsValid(command.Reason) && command.Actor.IsValid
        && command.IdempotencyKey is { Length: > 0 and <= PricingChange.MaxKeyLength } && command.IdempotencyKey.All(c => c is > ' ' and <= '~')
        && (command.Kind is PricingChangeKind.Create ? command.RuleId is null && command.BaseVersion is null : command.RuleId is not null && command.BaseVersion is >= 1);

    /// <summary>What is proposed (normalised): the same idempotency key must always propose exactly this.</summary>
    private static string Fingerprint(PricingChangeKind kind, PricingRuleScope scope, PricingRuleTerms? terms, Guid? ruleId, int? baseVersion) =>
        string.Join('|', kind, scope, terms?.ToString() ?? string.Empty, ruleId?.ToString("N") ?? string.Empty,
            baseVersion?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);

    private static string Target(PricingChange change) => $"pricing-change:{change.Id}";

    private static string? Summary(PricingRule? rule) =>
        rule is null ? null : $"rule:{rule.Id} v{rule.Version}: {(rule.IsActive ? rule.Terms.ToString() : "retired")}";

    [LoggerMessage(Level = LogLevel.Warning, EventName = "PricingChangeRefused", Message = "Security: staff member {StaffId} was refused a pricing change ({Rule}; change {ChangeId})")]
    private static partial void LogRefused(ILogger logger, string staffId, string rule, Guid changeId);
}
