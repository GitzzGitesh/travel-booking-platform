using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Pricing.Application;
using TravelBooking.Modules.Pricing.Domain;

namespace TravelBooking.Modules.Pricing.Infrastructure;

internal sealed class SqlPromoCodeStore(PricingDbContext db) : IPromoCodeStore
{
    public Task<PromoCode?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Set<PromoCode>().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);

    public Task<PromoCode?> FindLiveAsync(string code, CancellationToken cancellationToken) =>
        db.Set<PromoCode>().SingleOrDefaultAsync(
            c => c.Code == code && (c.Status == PromoCodeStatus.Proposed || c.Status == PromoCodeStatus.Active), cancellationToken);

    public Task<PromoCode?> FindByKeyAsync(string staffId, string idempotencyKey, CancellationToken cancellationToken) =>
        db.Set<PromoCode>().AsNoTracking().SingleOrDefaultAsync(c => c.ProposedBy == staffId && c.IdempotencyKey == idempotencyKey, cancellationToken);

    public async Task<IReadOnlyList<PromoCode>> ListAsync(
        PromoCodeStatus? status, (DateTimeOffset ProposedAt, Guid Id)? before, int limit, CancellationToken cancellationToken) =>
        await db.Set<PromoCode>().AsNoTracking()
            .Where(c => status == null || c.Status == status)
            .Where(c => before == null || c.ProposedAt < before.Value.ProposedAt || (c.ProposedAt == before.Value.ProposedAt && c.Id.CompareTo(before.Value.Id) < 0))
            .OrderByDescending(c => c.ProposedAt).ThenByDescending(c => c.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PromoCode>> ListOpenAsync(string currency, DateTimeOffset at, int limit, CancellationToken cancellationToken) =>
        await db.Set<PromoCode>().AsNoTracking()
            .Where(c => c.Listed && c.Status == PromoCodeStatus.Active && c.CurrencyCode == currency && c.ValidFrom <= at && c.ValidUntil > at && c.UsesHeld < c.MaxUses)
            .OrderBy(c => c.ValidUntil).ThenBy(c => c.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public Task<int> CountRedeemedAsync(Guid promoCodeId, CancellationToken cancellationToken) =>
        db.Set<PromoRedemption>().CountAsync(r => r.PromoCodeId == promoCodeId && r.Status == PromoRedemptionStatus.Redeemed, cancellationToken);

    public Task<PromoRedemption?> FindHeldAsync(Guid orderId, CancellationToken cancellationToken) =>
        db.Set<PromoRedemption>().SingleOrDefaultAsync(r => r.OrderId == orderId && r.Status != PromoRedemptionStatus.Released, cancellationToken);

    public Task<PromoRedemption?> FindRedemptionAsync(Guid redemptionId, CancellationToken cancellationToken) =>
        db.Set<PromoRedemption>().SingleOrDefaultAsync(r => r.Id == redemptionId, cancellationToken);

    public Task<int> CountHeldByCustomerAsync(Guid promoCodeId, string customerId, Guid exceptOrderId, CancellationToken cancellationToken) =>
        db.Set<PromoRedemption>().CountAsync(
            r => r.PromoCodeId == promoCodeId && r.CustomerId == customerId && r.Status != PromoRedemptionStatus.Released && r.OrderId != exceptOrderId, cancellationToken);

    public void Add(PromoCode code) => db.Set<PromoCode>().Add(code);

    public void Add(PromoRedemption redemption) => db.Set<PromoRedemption>().Add(redemption);

    public void Audit(AuditEntry entry) => db.Set<AuditEntry>().Add(entry);

    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception is DbUpdateConcurrencyException
            || exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
