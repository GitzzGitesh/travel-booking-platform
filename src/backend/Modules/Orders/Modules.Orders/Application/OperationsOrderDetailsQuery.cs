using TravelBooking.Modules.Access.Contracts;
using TravelBooking.Modules.Hotels.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Application;

/// <summary>A hotel item and the stay it booked.</summary>
internal sealed record OperationsHotelStay(OrderItem Item, HotelStay Stay);

/// <summary>Any order, for operations: its latest cancellation request and its hotel items' stays.</summary>
/// <param name="StaffNames">BO-1: display names of the staff on the timeline, by staff id (PII: for this staff read model only).</param>
internal sealed record OperationsOrderDetails(
    Order Order, CancellationRequest? Cancellation, IReadOnlyList<OperationsHotelStay> Stays, IReadOnlyDictionary<string, string> StaffNames);

/// <summary>
/// The operations order page: the order with what operations need to handle it with a property's desk (ADR 0030),
/// read through the Hotels query contract (ADR 0002, ADR 0015: queries). Non-personal facts only.
/// </summary>
internal sealed class OperationsOrderDetailsQuery(IOrderStore store, ICancellationRequestStore cancellations, IHotelStays hotels, IStaffDirectory staff)
{
    public const string StaffActorPrefix = "staff:";

    public async Task<OperationsOrderDetails?> GetAsync(Guid orderId, CancellationToken cancellationToken)
    {
        if (await store.FindAsync(orderId, cancellationToken) is not { } order)
        {
            return null;
        }

        var stays = new List<OperationsHotelStay>();
        foreach (var item in order.Items.Where(i => i.Product is OrderProduct.Hotel))
        {
            if (await hotels.GetStayAsync(item.SelectedOfferId, cancellationToken) is { } stay)
            {
                stays.Add(new OperationsHotelStay(item, stay));
            }
        }

        // BO-1: who acted, by name, through the Access query contract (never stored here).
        var staffIds = order.Timeline.Select(e => e.Actor).Where(a => a.StartsWith(StaffActorPrefix, StringComparison.Ordinal))
            .Select(a => a[StaffActorPrefix.Length..]).Distinct(StringComparer.Ordinal).Take(IStaffDirectory.MaxIds).ToList();
        var names = staffIds.Count == 0 ? new Dictionary<string, string>() : await staff.FindDisplayNamesAsync(staffIds, cancellationToken);
        return new OperationsOrderDetails(order, await cancellations.FindLatestForOrderAsync(order.Id, cancellationToken), stays, names);
    }
}
