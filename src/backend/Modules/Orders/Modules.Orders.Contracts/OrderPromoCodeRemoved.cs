using TravelBooking.BuildingBlocks.Background;

namespace TravelBooking.Modules.Orders.Contracts;

/// <summary>
/// The order no longer uses a promo code (ADR 0054): the customer removed it, a new price voided it, or the booking was
/// cancelled before it was charged. Pricing gives the use back. Published in the same save as the change.
/// </summary>
/// <param name="OrderRevision">The order's revision after the change: a code applied again later has the same or a higher one,
/// and this event never releases that.</param>
[IntegrationEventName("orders.OrderPromoCodeRemoved")]
public sealed record OrderPromoCodeRemoved(Guid EventId, DateTimeOffset OccurredAt, Guid OrderId, int OrderRevision, string? CorrelationId) : IIntegrationEvent;
