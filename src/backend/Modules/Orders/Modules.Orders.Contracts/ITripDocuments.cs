using System.Text;
using TravelBooking.BuildingBlocks.Background;

namespace TravelBooking.Modules.Orders.Contracts;

/// <summary>
/// The PDF of an order's confirmed bookings (ADR 0053): the e-ticket itinerary of each flight and the voucher of each hotel
/// stay. Rendered on demand from what is booked now, and never stored: a caller sends it on and forgets it.
/// </summary>
public interface ITripDocuments
{
    /// <summary>
    /// The order's document, or null when there is nothing to render: no confirmed booking, or facts that cannot be read
    /// (for example, anonymised travellers). The caller is trusted with the order id: it checks no ownership.
    /// </summary>
    Task<TripDocument?> RenderAsync(Guid orderId, CancellationToken cancellationToken);
}

/// <summary>A rendered PDF. It names the travellers (personal data): never logged, never stored.</summary>
public sealed record TripDocument(string FileName, byte[] Content)
{
    public const string ContentType = "application/pdf";

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"FileName = {FileName}, Content = [{Content.Length} bytes]");
        return true;
    }
}

/// <summary>Who asked for the documents again: the customer, or staff on their behalf (back-office plan, BO-6).</summary>
public enum TripDocumentsRequestedBy
{
    Customer,
    Staff,
}

/// <summary>
/// The order's travel documents are to be emailed again to its contact (CUS-16): published in the same save as the request
/// that was counted against the limit, so one request is one email. Non-personal facts only.
/// </summary>
[IntegrationEventName("orders.TripDocumentsResendRequested")]
public sealed record TripDocumentsResendRequested(
    Guid EventId, DateTimeOffset OccurredAt, Guid OrderId, Guid RequestId, TripDocumentsRequestedBy RequestedBy, IReadOnlyList<string> BookingReferences,
    string? CorrelationId) : IIntegrationEvent;
