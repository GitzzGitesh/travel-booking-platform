namespace TravelBooking.Modules.Orders.Domain;

/// <summary>
/// A customer's request to be emailed their travel documents again (CUS-16): counted against the daily limit. One per
/// customer and idempotency key, and one per order and <see cref="Sequence"/>: two requests that counted the same earlier
/// ones cannot both be stored, so parallel requests never pass the limit (both enforced by the database).
/// </summary>
internal sealed class TripDocumentResendRequest
{
    private TripDocumentResendRequest()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrderId { get; private set; }

    public string CustomerId { get; private set; } = string.Empty;

    public string IdempotencyKey { get; private set; } = string.Empty;

    /// <summary>1 for the order's first request, then one more each time.</summary>
    public int Sequence { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    public static TripDocumentResendRequest For(Guid orderId, string customerId, string idempotencyKey, int sequence, DateTimeOffset at) => new()
    {
        Id = Guid.NewGuid(),
        OrderId = orderId,
        CustomerId = customerId,
        IdempotencyKey = idempotencyKey,
        Sequence = sequence,
        RequestedAt = at,
    };
}
