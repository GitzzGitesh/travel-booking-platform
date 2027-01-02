using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Hotels.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Application;

/// <summary>What one order item booked: its flights, or its hotel stay (each null when the product's module has none).</summary>
internal sealed record BookedItemDetails(FlightItinerary? Flight, HotelStay? Hotel);

/// <summary>The customer's own order, its latest cancellation request, what each of its items booked, and its refunds (CUS-19).</summary>
internal sealed record CustomerOrderDetails(
    Order Order, CancellationRequest? Cancellation, IReadOnlyDictionary<Guid, BookedItemDetails> Booked, IReadOnlyList<RefundCase> Refunds);

/// <summary>
/// The customer's own order page (QA BUG-002) and My trips: an order, found only for its owner, with what each item booked,
/// read through the product modules' query contracts (ADR 0002, ADR 0015: queries).
/// </summary>
internal sealed class CustomerOrderDetailsQuery(
    IOrderStore store, ICancellationRequestStore cancellations, IRefundCaseStore refunds, IFlightItineraries flights, IHotelStays hotels)
{
    public async Task<CustomerOrderDetails?> GetOwnedAsync(Guid orderId, string customerId, CancellationToken cancellationToken)
    {
        if (await store.FindOwnedAsync(orderId, customerId, cancellationToken) is not { } order)
        {
            return null;
        }

        return new CustomerOrderDetails(order, await cancellations.FindLatestForOrderAsync(order.Id, cancellationToken),
            await DescribeAsync([order], cancellationToken), await refunds.FindForOrderAsync(order.Id, cancellationToken));
    }

    /// <summary>
    /// What each item of these orders (already the customer's own) booked, by item id. One read for all the flights and one
    /// for all the stays, each only when there are any: meant for one page of orders, at most <c>MaxPageSize</c>.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, BookedItemDetails>> DescribeAsync(IEnumerable<Order> orders, CancellationToken cancellationToken)
    {
        var items = orders.SelectMany(order => order.Items).ToList();
        var stayIds = items.Where(item => item.Product is OrderProduct.Hotel).Select(item => item.SelectedOfferId).ToList();
        var flightIds = items.Where(item => item.Product is not OrderProduct.Hotel).Select(item => item.SelectedOfferId).ToList();
        var stays = stayIds.Count > 0 ? await hotels.GetStaysAsync(stayIds, cancellationToken) : null;
        var itineraries = flightIds.Count > 0 ? await flights.GetItinerariesAsync(flightIds, cancellationToken) : null;
        return items.ToDictionary(
            item => item.Id,
            item => new BookedItemDetails(itineraries?.GetValueOrDefault(item.SelectedOfferId), stays?.GetValueOrDefault(item.SelectedOfferId)));
    }
}
