using Microsoft.Extensions.Logging;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Pricing.Domain;

namespace TravelBooking.Modules.Pricing.Application;

/// <summary>A promo code proposal as it arrives (amounts as decimals; the endpoint parses the strings).</summary>
internal sealed record ProposePromoCode(
    string Code, PromoProduct Product, string Currency, PromoDiscountKind Kind, decimal Value, decimal? MaxDiscount, decimal? MinimumSpend,
    DateTimeOffset ValidFrom, DateTimeOffset ValidUntil, int MaxUses, int MaxUsesPerCustomer, string Reason, string IdempotencyKey, PricingActor Actor, AuditSource Source, bool Listed = false);

internal enum PromoCodeOutcome
{
    Done,

    /// <summary>The same key and proposal again: the code it proposed (nothing new).</summary>
    Replayed,
    IdempotencyConflict,
    Invalid,
    NotFound,

    /// <summary>The same code is already proposed or active.</summary>
    Exists,
    IllegalState,
    SelfApproval,
    WithdrawalOnly,
    Expired,

    /// <summary>Changed at the same time: nothing was saved; try again.</summary>
    Conflict,
}

/// <summary>
/// Promo codes with maker-checker (ADR 0054), as <see cref="PricingChangeHandler"/> does for the rules: a proposal with a
/// ticket reason under an idempotency key, live only when a different staff member approves it. Every step is audited in
/// the same save; maker-checker refusals are security events.
/// </summary>
internal sealed partial class PromoCodeHandler(IPromoCodeStore store, TimeProvider timeProvider, ILogger<PromoCodeHandler> logger)
{
    public const string ProposeAction = "pricing.promo.propose";
    public const string ApproveAction = "pricing.promo.approve";
    public const string RejectAction = "pricing.promo.reject";
    public const string WithdrawAction = "pricing.promo.withdraw";
    public const string LapseAction = "pricing.promo.lapse";
    public const string RetireAction = "pricing.promo.retire";

    private const int _retireAttempts = 5;

    public async Task<(PromoCodeOutcome Outcome, PromoCode? Code)> ProposeAsync(ProposePromoCode command, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (!AuditReasons.IsValid(command.Reason) || !command.Actor.IsValid
            || command.IdempotencyKey is not { Length: > 0 and <= PricingChange.MaxKeyLength } || !command.IdempotencyKey.All(c => c is > ' ' and <= '~')
            || PromoCode.Normalise(command.Code) is not { } code
            || PromoTerms.Create(command.Product, command.Currency, command.Kind, command.Value, command.MaxDiscount, command.MinimumSpend,
                command.ValidFrom, command.ValidUntil, command.MaxUses, command.MaxUsesPerCustomer) is not { } terms)
        {
            return (PromoCodeOutcome.Invalid, null);
        }

        var fingerprint = $"{code}|{terms}{(command.Listed ? "|listed" : null)}"; // unlisted reads as before, so old keys still replay
        if (await ReplayAsync(command, fingerprint, cancellationToken) is { } replay)
        {
            return replay;
        }

        if (terms.ValidUntil <= now)
        {
            return (PromoCodeOutcome.Invalid, null); // after the replay check: a repeat of an old proposal still answers
        }

        if (await store.FindLiveAsync(code, cancellationToken) is { } live)
        {
            if (!live.Lapse(now).IsSuccess)
            {
                return (PromoCodeOutcome.Exists, null);
            }

            store.Audit(AuditEntry.For(command.Source, now, "system", LapseAction, Target(live), nameof(PromoCodeStatus.Proposed), Summary(live)));
        }

        var proposed = PromoCode.Propose(code, terms, command.Reason, command.Actor.StaffId, command.Actor.ObjectId, command.IdempotencyKey, fingerprint, now, command.Listed);
        store.Add(proposed);
        store.Audit(AuditEntry.For(command.Source, now, command.Actor.Audited, ProposeAction, Target(proposed), null, $"{Summary(proposed)}; {command.Reason}"));
        if (await store.TrySaveAsync(cancellationToken))
        {
            return (PromoCodeOutcome.Done, proposed);
        }

        // A parallel request won: the same key (a replay or a conflict), or the same code.
        return await ReplayAsync(command, fingerprint, cancellationToken) ?? (PromoCodeOutcome.Exists, null);
    }

    public Task<(PromoCodeOutcome Outcome, PromoCode? Code)> DecideAsync(
        Guid id, bool approve, string reason, PricingActor decider, AuditSource source, CancellationToken cancellationToken) =>
        ChangeAsync(id, approve ? ApproveAction : RejectAction, reason, decider, source,
            (code, now) => approve ? code.Approve(decider.StaffId, decider.ObjectId, reason, now) : code.Reject(decider.StaffId, decider.ObjectId, reason, now),
            cancellationToken);

    public Task<(PromoCodeOutcome Outcome, PromoCode? Code)> WithdrawAsync(
        Guid id, string reason, PricingActor proposer, AuditSource source, CancellationToken cancellationToken) =>
        ChangeAsync(id, WithdrawAction, reason, proposer, source, (code, now) => code.Withdraw(proposer.StaffId, reason, now), cancellationToken);

    /// <summary>Takes effect at once, by one person: it only ends an offer. Customers using a busy code change it all the time, so a lost race is tried again.</summary>
    public async Task<(PromoCodeOutcome Outcome, PromoCode? Code)> RetireAsync(
        Guid id, string reason, PricingActor actor, AuditSource source, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var result = await ChangeAsync(id, RetireAction, reason, actor, source, (code, now) => code.Retire(actor.StaffId, now), cancellationToken);
            if (result.Outcome is not PromoCodeOutcome.Conflict || attempt == _retireAttempts)
            {
                return result;
            }
        }
    }

    private async Task<(PromoCodeOutcome Outcome, PromoCode? Code)> ChangeAsync(
        Guid id, string action, string reason, PricingActor actor, AuditSource source, Func<PromoCode, DateTimeOffset, Result<PromoCodeStatus, PromoCodeError>> change,
        CancellationToken cancellationToken)
    {
        if (!AuditReasons.IsValid(reason) || !actor.IsValid)
        {
            return (PromoCodeOutcome.Invalid, null);
        }

        if (await store.FindAsync(id, cancellationToken) is not { } code)
        {
            return (PromoCodeOutcome.NotFound, null);
        }

        var now = timeProvider.GetUtcNow();
        var before = code.Status.ToString();
        var changed = change(code, now);
        if (!changed.IsSuccess)
        {
            if (changed.Error is PromoCodeError.SelfApproval or PromoCodeError.WithdrawalOnly)
            {
                LogRefused(logger, actor.StaffId, changed.Error.ToString(), code.Id); // a maker-checker refusal is a security event
            }

            return (changed.Error switch
            {
                PromoCodeError.SelfApproval => PromoCodeOutcome.SelfApproval,
                PromoCodeError.WithdrawalOnly => PromoCodeOutcome.WithdrawalOnly,
                PromoCodeError.Expired => PromoCodeOutcome.Expired,
                _ => PromoCodeOutcome.IllegalState,
            }, null);
        }

        store.Audit(AuditEntry.For(source, now, actor.Audited, action, Target(code), before, $"{Summary(code)}; {reason}"));
        return await store.TrySaveAsync(cancellationToken) ? (PromoCodeOutcome.Done, code) : (PromoCodeOutcome.Conflict, null);
    }

    private async Task<(PromoCodeOutcome, PromoCode?)?> ReplayAsync(ProposePromoCode command, string fingerprint, CancellationToken cancellationToken) =>
        await store.FindByKeyAsync(command.Actor.StaffId, command.IdempotencyKey, cancellationToken) is { } existing
            ? (existing.RequestFingerprint == fingerprint ? PromoCodeOutcome.Replayed : PromoCodeOutcome.IdempotencyConflict, existing)
            : null;

    private static string Target(PromoCode code) => $"promo-code:{code.Id}";

    private static string Summary(PromoCode code) => $"{code.Status}: {code.Code} {code.Terms}{(code.Listed ? " listed" : null)}";

    [LoggerMessage(Level = LogLevel.Warning, EventName = "PromoCodeChangeRefused", Message = "Security: staff member {StaffId} was refused a promo code change ({Rule}; promo code {PromoCodeId})")]
    private static partial void LogRefused(ILogger logger, string staffId, string rule, Guid promoCodeId);
}
