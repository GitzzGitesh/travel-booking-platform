using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Application;

internal interface ITripDocumentResendStore
{
    void Add(TripDocumentResendRequest request);

    Task<TripDocumentResendRequest?> FindByKeyAsync(string customerId, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>How many of the order's requests were made after <paramref name="since"/>, and the order's last sequence number (0 for none).</summary>
    Task<(int Recent, int LastSequence)> CountAsync(Guid orderId, DateTimeOffset since, CancellationToken cancellationToken);
}

internal enum TripDocumentResendOutcome
{
    Done,

    /// <summary>The same key for the same order again: the request it made.</summary>
    Replayed,

    /// <summary>The same key for another order: refused.</summary>
    IdempotencyConflict,
    Invalid,
    NotFound,

    /// <summary>Nothing of the order is a confirmed booking now.</summary>
    NoDocuments,

    /// <summary>The order's documents were already sent again as often as a day allows.</summary>
    LimitReached,
    Conflict,
}

/// <summary>
/// The customer asks for their travel documents again (CUS-16): at most <see cref="MaxPerDay"/> per order in any 24 hours.
/// The request and its event are one save, so each request is one email and a refused one writes nothing. It is not a state
/// change, so it adds no timeline entry.
/// </summary>
internal sealed class TripDocumentResendHandler(IOrderStore orders, ITripDocumentResendStore requests, TimeProvider timeProvider)
{
    public const int MaxPerDay = 3;
    private const int _attempts = MaxPerDay + 1;

    public async Task<(TripDocumentResendOutcome Outcome, TripDocumentResendRequest? Request)> RequestAsync(
        Guid orderId, string customerId, string? idempotencyKey, string? correlationId, CancellationToken cancellationToken)
    {
        if (!CreateOrderHandler.IsValidKey(idempotencyKey))
        {
            return (TripDocumentResendOutcome.Invalid, null);
        }

        // A parallel request that took the same sequence number makes the save fail: counted again, at most once per
        // request the day allows, after which the limit itself answers.
        for (var attempt = 0; attempt < _attempts; attempt++)
        {
            if (await requests.FindByKeyAsync(customerId, idempotencyKey!, cancellationToken) is { } existing)
            {
                return existing.OrderId == orderId ? (TripDocumentResendOutcome.Replayed, existing) : (TripDocumentResendOutcome.IdempotencyConflict, null);
            }

            if (await orders.FindOwnedAsync(orderId, customerId, cancellationToken) is not { } order)
            {
                return (TripDocumentResendOutcome.NotFound, null);
            }

            var items = TripDocumentModelBuilder.DocumentedItems(order);
            if (items.Count == 0)
            {
                return (TripDocumentResendOutcome.NoDocuments, null);
            }

            var now = timeProvider.GetUtcNow();
            var (recent, last) = await requests.CountAsync(orderId, now.AddHours(-24), cancellationToken);
            if (recent >= MaxPerDay)
            {
                return (TripDocumentResendOutcome.LimitReached, null);
            }

            var request = TripDocumentResendRequest.For(orderId, customerId, idempotencyKey!, last + 1, now);
            requests.Add(request);
            orders.Publish(
                new TripDocumentsResendRequested(Guid.NewGuid(), now, orderId, request.Id, TripDocumentsRequestedBy.Customer, [.. items.Select(i => i.SupplierLocator!)], correlationId),
                correlationId);
            if (await orders.TrySaveAsync(cancellationToken))
            {
                return (TripDocumentResendOutcome.Done, request);
            }
        }

        return (TripDocumentResendOutcome.Conflict, null);
    }
}
