using Microsoft.EntityFrameworkCore;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.Modules.Orders.Contracts;

namespace TravelBooking.Modules.Flights.Infrastructure;

/// <summary>
/// Deletes selections whose offer expired more than <see cref="RowRetention.Period"/> ago, in small batches (ADR 0060). One
/// an order uses is kept for ever: Orders is asked once, and the answer is stored so the row is not looked at again. If
/// Orders cannot answer, the run fails and deletes nothing.
/// </summary>
internal sealed class PurgeExpiredSelectionsJob(FlightsDbContext db, IOrderedSelections orders, TimeProvider timeProvider) : IBackgroundJob
{
    public const string Name = "flights.purge-expired-selections";

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var startedAt = timeProvider.GetUtcNow();
        var before = startedAt - RowRetention.Period;
        var deleted = 0;
        while (!BackgroundJobRun.IsOver(startedAt, timeProvider))
        {
            var ids = await Expired(before).OrderBy(s => s.OfferExpiresAt).Select(s => s.Id).Take(RowRetention.BatchSize).ToListAsync(cancellationToken);
            if (ids.Count == 0)
            {
                break;
            }

            var ordered = await orders.FindOrderedAsync(ids, cancellationToken);
            if (ordered.Count > 0)
            {
                await db.SelectedOffers.Where(s => ordered.Contains(s.Id))
                    .ExecuteUpdateAsync(set => set.SetProperty(s => EF.Property<bool>(s, FlightsDbContext.KeptForOrder), true), cancellationToken);
            }

            // Still expired when deleted: a selection renewed at the supplier since it was read stays.
            var unused = ids.Except(ordered).ToList();
            deleted += await Expired(before).Where(s => unused.Contains(s.Id)).ExecuteDeleteAsync(cancellationToken);
        }

        return deleted;
    }

    private IQueryable<Domain.SelectedOffer> Expired(DateTimeOffset before) =>
        db.SelectedOffers.Where(s => !EF.Property<bool>(s, FlightsDbContext.KeptForOrder) && s.OfferExpiresAt < before);
}
