using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Pricing.Application;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;

namespace TravelBooking.Modules.Pricing.UnitTests;

/// <summary>An in-memory store: saved state only changes on a save (pending additions are discarded when a save fails).</summary>
internal sealed class FakePricingStore : IPricingStore
{
    private readonly List<PricingRule> _pendingRules = [];
    private readonly List<PricingChange> _pendingChanges = [];
    private readonly List<AuditEntry> _pendingAudit = [];

    public List<PricingRule> Rules { get; } = [];

    public List<PricingChange> Changes { get; } = [];

    public List<AuditEntry> SavedAudit { get; } = [];

    public Exception? ReadFailure { get; set; }

    public bool FailNextSave { get; set; }

    public int RuleReads { get; private set; }

    public int Saves { get; private set; }

    public Task<IReadOnlyList<PricingRule>> FindActiveRulesAsync(
        IReadOnlyCollection<PricingProduct> products, IReadOnlyCollection<string> currencies, CancellationToken cancellationToken)
    {
        RuleReads++;
        if (ReadFailure is not null)
        {
            throw ReadFailure;
        }

        return Task.FromResult<IReadOnlyList<PricingRule>>([.. Rules.Where(r => r.IsActive && products.Contains(r.Product) && currencies.Contains(r.CurrencyCode))]);
    }

    public Task<IReadOnlyList<PricingRule>> FindRulesAsync(
        PricingProduct? product, string? currency, (DateTimeOffset ActiveSince, Guid Id)? after, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PricingRule>>([.. Rules.Where(r => r.IsActive).Take(limit)]);

    public Task<PricingRule?> FindRuleAsync(Guid ruleId, CancellationToken cancellationToken) => Task.FromResult(Rules.SingleOrDefault(r => r.Id == ruleId));

    public Task<PricingRule?> FindActiveRuleAsync(PricingRuleScope scope, CancellationToken cancellationToken) =>
        Task.FromResult(Rules.SingleOrDefault(r => r.IsActive && r.Scope == scope));

    public Task<PricingChange?> FindChangeAsync(Guid changeId, CancellationToken cancellationToken) => Task.FromResult(Changes.SingleOrDefault(c => c.Id == changeId));

    public Task<PricingChange?> FindPendingChangeAsync(PricingRuleScope scope, CancellationToken cancellationToken) =>
        Task.FromResult(Changes.SingleOrDefault(c => c.Status is PricingChangeStatus.Pending && c.Scope == scope));

    public Task<PricingChange?> FindChangeByKeyAsync(string staffId, string idempotencyKey, CancellationToken cancellationToken) =>
        Task.FromResult(Changes.SingleOrDefault(c => c.RequestedBy == staffId && c.IdempotencyKey == idempotencyKey));

    public Task<IReadOnlyList<PricingChange>> FindChangesAsync(
        PricingChangeStatus status, (DateTimeOffset RequestedAt, Guid Id)? before, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PricingChange>>([.. Changes.Where(c => c.Status == status).Take(limit)]);

    public void Add(PricingRule rule) => _pendingRules.Add(rule);

    public void Add(PricingChange change) => _pendingChanges.Add(change);

    public void Audit(AuditEntry entry) => _pendingAudit.Add(entry);

    public Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        if (FailNextSave)
        {
            FailNextSave = false;
            _pendingRules.Clear();
            _pendingChanges.Clear();
            _pendingAudit.Clear();
            return Task.FromResult(false);
        }

        Saves++;
        Rules.AddRange(_pendingRules);
        Changes.AddRange(_pendingChanges);
        SavedAudit.AddRange(_pendingAudit);
        _pendingRules.Clear();
        _pendingChanges.Clear();
        _pendingAudit.Clear();
        return Task.FromResult(true);
    }
}
