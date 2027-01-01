using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Pricing.Application;
using TravelBooking.Modules.Pricing.Domain;

namespace TravelBooking.Modules.Pricing.UnitTests;

/// <summary>An in-memory store: additions are kept only by a save. A failed save loses additions, not changes to loaded entities.</summary>
internal sealed class FakePromoCodeStore : IPromoCodeStore
{
    private readonly List<PromoCode> _pendingCodes = [];
    private readonly List<PromoRedemption> _pendingRedemptions = [];
    private readonly List<AuditEntry> _pendingAudit = [];

    public List<PromoCode> Codes { get; } = [];

    public List<PromoRedemption> Redemptions { get; } = [];

    public List<AuditEntry> SavedAudit { get; } = [];

    public Exception? ReadFailure { get; set; }

    public bool SavesFail { get; set; }

    public int SaveAttempts { get; private set; }

    public Task<PromoCode?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Codes.SingleOrDefault(c => c.Id == id));

    public Task<PromoCode?> FindLiveAsync(string code, CancellationToken cancellationToken) =>
        Task.FromResult(Codes.SingleOrDefault(c => c.Code == code && c.Status is PromoCodeStatus.Proposed or PromoCodeStatus.Active && c.Code == code));

    public Task<PromoCode?> FindByKeyAsync(string staffId, string idempotencyKey, CancellationToken cancellationToken) =>
        Task.FromResult(Codes.SingleOrDefault(c => c.ProposedBy == staffId && c.IdempotencyKey == idempotencyKey));

    public Task<IReadOnlyList<PromoCode>> ListAsync(PromoCodeStatus? status, (DateTimeOffset ProposedAt, Guid Id)? before, int limit, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<PromoCode>> ListOpenAsync(string currency, DateTimeOffset at, int limit, CancellationToken cancellationToken) => ReadFailure is { } failure
        ? throw failure
        : Task.FromResult<IReadOnlyList<PromoCode>>([.. Codes.Where(c => c.Listed && c.IsOpen(at) && c.CurrencyCode == currency).OrderBy(c => c.ValidUntil).Take(limit)]);

    public Task<int> CountRedeemedAsync(Guid promoCodeId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<PromoRedemption?> FindHeldAsync(Guid orderId, CancellationToken cancellationToken) => ReadFailure is { } failure
        ? throw failure
        : Task.FromResult(Redemptions.SingleOrDefault(r => r.OrderId == orderId && r.Status is not PromoRedemptionStatus.Released));

    public Task<PromoRedemption?> FindRedemptionAsync(Guid redemptionId, CancellationToken cancellationToken) =>
        Task.FromResult(Redemptions.SingleOrDefault(r => r.Id == redemptionId));

    public Task<int> CountHeldByCustomerAsync(Guid promoCodeId, string customerId, Guid exceptOrderId, CancellationToken cancellationToken) =>
        Task.FromResult(Redemptions.Count(r => r.PromoCodeId == promoCodeId && r.CustomerId == customerId && r.Status is not PromoRedemptionStatus.Released && r.OrderId != exceptOrderId));

    public void Add(PromoCode code) => _pendingCodes.Add(code);

    public void Add(PromoRedemption redemption) => _pendingRedemptions.Add(redemption);

    public void Audit(AuditEntry entry) => _pendingAudit.Add(entry);

    public Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        SaveAttempts++;
        if (!SavesFail)
        {
            Codes.AddRange(_pendingCodes);
            Redemptions.AddRange(_pendingRedemptions);
            SavedAudit.AddRange(_pendingAudit);
        }

        _pendingCodes.Clear();
        _pendingRedemptions.Clear();
        _pendingAudit.Clear();
        return Task.FromResult(!SavesFail);
    }
}
