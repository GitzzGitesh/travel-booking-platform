using Microsoft.EntityFrameworkCore;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Infrastructure;

internal sealed class SqlOrderedSelections(OrdersDbContext db) : IOrderedSelections
{
    public async Task<IReadOnlyList<Guid>> FindOrderedAsync(IReadOnlyCollection<Guid> selectionIds, CancellationToken cancellationToken) =>
        await db.Set<OrderItem>().AsNoTracking()
            .Where(i => selectionIds.Contains(i.SelectedOfferId))
            .Select(i => i.SelectedOfferId)
            .ToListAsync(cancellationToken);
}
