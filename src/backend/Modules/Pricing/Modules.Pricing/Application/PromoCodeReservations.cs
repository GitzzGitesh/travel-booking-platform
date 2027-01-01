using Microsoft.Extensions.Logging;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;

namespace TravelBooking.Modules.Pricing.Application;

internal interface IPromoCodeStore
{
    /// <summary>Tracked.</summary>
    Task<PromoCode?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Tracked: the code's proposed or active entry, if any (at most one: unique index).</summary>
    Task<PromoCode?> FindLiveAsync(string code, CancellationToken cancellationToken);

    /// <summary>Read-only: what this staff member proposed under this idempotency key.</summary>
    Task<PromoCode?> FindByKeyAsync(string staffId, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>Read-only, newest first; <paramref name="before"/> is the cursor (the last one's time and id).</summary>
    Task<IReadOnlyList<PromoCode>> ListAsync(PromoCodeStatus? status, (DateTimeOffset ProposedAt, Guid Id)? before, int limit, CancellationToken cancellationToken);

    /// <summary>Read-only: the listed codes open at this moment in this currency, soonest to end first.</summary>
    Task<IReadOnlyList<PromoCode>> ListOpenAsync(string currency, DateTimeOffset at, int limit, CancellationToken cancellationToken);

    /// <summary>How many of the code's uses were redeemed (the rest of its held uses are reserved).</summary>
    Task<int> CountRedeemedAsync(Guid promoCodeId, CancellationToken cancellationToken);

    /// <summary>Tracked: the order's redemption that is not released, if any (at most one: unique index).</summary>
    Task<PromoRedemption?> FindHeldAsync(Guid orderId, CancellationToken cancellationToken);

    Task<PromoRedemption?> FindRedemptionAsync(Guid redemptionId, CancellationToken cancellationToken);

    /// <summary>The customer's uses of the code that are not released, other than this order's.</summary>
    Task<int> CountHeldByCustomerAsync(Guid promoCodeId, string customerId, Guid exceptOrderId, CancellationToken cancellationToken);

    void Add(PromoCode code);

    void Add(PromoRedemption redemption);

    void Audit(AuditEntry entry);

    /// <summary>Saves; false (and nothing kept) on a concurrent change or a unique-constraint conflict.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}

/// <summary><see cref="IPromoCodes"/> (ADR 0054). A lost race is read again and decided again, never assumed.</summary>
internal sealed class PromoCodeReservations(IPromoCodeStore store, TimeProvider timeProvider) : IPromoCodes
{
    internal const int Attempts = 5;
    internal const int MaxOffers = 20;

    public async Task<IReadOnlyList<PromoOffer>> ListOffersAsync(PromoOffersRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var offers = new List<PromoOffer>();
            foreach (var code in await store.ListOpenAsync(request.CustomerTotal.Currency.Value, timeProvider.GetUtcNow(), MaxOffers, cancellationToken))
            {
                // Only what would really work on this order: the very computation a reservation makes.
                if (PromoCalculator.Discount(code.Terms, request.Product, request.CustomerTotal) is { IsSuccess: true } discount
                    && await store.CountHeldByCustomerAsync(code.Id, request.CustomerId, request.OrderId, cancellationToken) < code.MaxUsesPerCustomer)
                {
                    offers.Add(new PromoOffer(code.Code, discount.Value, code.Kind is PromoDiscountKind.Percent ? code.Value : null, code.ValidUntil));
                }
            }

            return [.. offers.OrderByDescending(o => o.Discount.Amount)];
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new PricingUnavailableException(exception);
        }
    }

    public async Task<Result<PromoReservation, PromoRejection>> ReserveAsync(PromoReservationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (PromoCode.Normalise(request.Code) is not { } code)
        {
            return Rejected(PromoRejection.Invalid);
        }

        try
        {
            for (var attempt = 0; attempt < Attempts; attempt++)
            {
                if (await TryReserveAsync(request, code, cancellationToken) is { } result)
                {
                    return result;
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new PricingUnavailableException(exception);
        }

        throw new PricingUnavailableException(new InvalidOperationException("The promo code kept changing."));
    }

    // Null when another request changed the code or the order's use first: nothing was saved.
    private async Task<Result<PromoReservation, PromoRejection>?> TryReserveAsync(PromoReservationRequest request, string code, CancellationToken cancellationToken)
    {
        var held = await store.FindHeldAsync(request.OrderId, cancellationToken);
        if (held is { Status: PromoRedemptionStatus.Redeemed })
        {
            return Rejected(PromoRejection.Invalid); // the order is settled: Orders never asks then
        }

        var current = held is null ? null : await store.FindAsync(held.PromoCodeId, cancellationToken);
        PromoCode? wanted;
        if (current?.Code == code)
        {
            wanted = current; // already held for this order: its dates and limits were checked then
        }
        else
        {
            wanted = await store.FindLiveAsync(code, cancellationToken);
            if (wanted is null || !wanted.IsOpen(timeProvider.GetUtcNow()))
            {
                return Rejected(PromoRejection.Invalid);
            }
        }

        var discount = PromoCalculator.Discount(wanted.Terms, request.Product, request.CustomerTotal);
        if (!discount.IsSuccess)
        {
            return Rejected(discount.Error);
        }

        // Counted under the code's rowversion: a parallel use of the same code makes this save fail, and it is counted again.
        if (wanted != current && await store.CountHeldByCustomerAsync(wanted.Id, request.CustomerId, request.OrderId, cancellationToken) >= wanted.MaxUsesPerCustomer)
        {
            return Rejected(PromoRejection.AlreadyUsed);
        }

        if (held is null)
        {
            held = PromoRedemption.Reserve(wanted, request.OrderId, request.OrderRevision, request.CustomerId, discount.Value, timeProvider.GetUtcNow());
            store.Add(held);
        }
        else
        {
            held.Requote(current!, wanted, request.OrderRevision, discount.Value);
        }

        return await store.TrySaveAsync(cancellationToken)
            ? Result<PromoReservation, PromoRejection>.Success(new PromoReservation(held.Id, wanted.Code, discount.Value))
            : null;
    }

    private static Result<PromoReservation, PromoRejection> Rejected(PromoRejection reason) => Result<PromoReservation, PromoRejection>.Failure(reason);
}

/// <summary>
/// What Orders' events do to a held use (ADR 0054). Each acts on the state it finds, so a duplicate or late event changes
/// nothing (no inbox needed). A lost race throws: the outbox delivers the event again.
/// </summary>
internal sealed partial class PromoRedemptionSettlement(IPromoCodeStore store, TimeProvider timeProvider, ILogger<PromoRedemptionSettlement> logger)
    : IIntegrationEventHandler<OrderBookingSettled>, IIntegrationEventHandler<OrderAbandoned>, IIntegrationEventHandler<OrderPromoCodeRemoved>
{
    /// <summary>Redeemed when the charged items carry the discount; otherwise the order's use, if any, is given back.</summary>
    public async Task HandleAsync(OrderBookingSettled integrationEvent, CancellationToken cancellationToken)
    {
        if (integrationEvent.Outcome is BookingOutcome.NotBooked || integrationEvent.PromoRedemptionId is not { } redemptionId)
        {
            await ReleaseAsync(integrationEvent.OrderId, null, cancellationToken);
            return;
        }

        // The order's held use, whichever it is (an order has one); none held means it was released before (ADR 0040).
        var redemption = await store.FindHeldAsync(integrationEvent.OrderId, cancellationToken) ?? await store.FindRedemptionAsync(redemptionId, cancellationToken);
        if (redemption is null || redemption.OrderId != integrationEvent.OrderId)
        {
            LogUnknown(logger, redemptionId, integrationEvent.OrderId);
            return;
        }

        var wasReleased = redemption.Status is PromoRedemptionStatus.Released;
        if (redemption.Redeem(await CodeOf(redemption, cancellationToken), timeProvider.GetUtcNow()))
        {
            await SaveAsync(integrationEvent.OrderId, cancellationToken);
            if (wasReleased)
            {
                LogRedeemedLate(logger, redemption.Id, integrationEvent.OrderId);
            }
        }
    }

    public Task HandleAsync(OrderAbandoned integrationEvent, CancellationToken cancellationToken) => ReleaseAsync(integrationEvent.OrderId, null, cancellationToken);

    public Task HandleAsync(OrderPromoCodeRemoved integrationEvent, CancellationToken cancellationToken) =>
        ReleaseAsync(integrationEvent.OrderId, integrationEvent.OrderRevision, cancellationToken);

    private async Task ReleaseAsync(Guid orderId, int? removedAtRevision, CancellationToken cancellationToken)
    {
        // A use asked for at or after the removal is the customer applying a code again: this event is late for it.
        if (await store.FindHeldAsync(orderId, cancellationToken) is { } redemption
            && !(removedAtRevision is { } revision && redemption.OrderRevision >= revision)
            && redemption.Release(await CodeOf(redemption, cancellationToken), timeProvider.GetUtcNow()))
        {
            await SaveAsync(orderId, cancellationToken);
        }
    }

    private async Task<PromoCode> CodeOf(PromoRedemption redemption, CancellationToken cancellationToken) =>
        await store.FindAsync(redemption.PromoCodeId, cancellationToken) ?? throw new InvalidOperationException($"Promo redemption {redemption.Id} has no code.");

    private async Task SaveAsync(Guid orderId, CancellationToken cancellationToken)
    {
        if (!await store.TrySaveAsync(cancellationToken))
        {
            throw new InvalidOperationException($"The promo code of order {orderId} changed concurrently.");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, EventName = "PromoRedeemedLate",
        Message = "Promo redemption {RedemptionId} of order {OrderId} was released and is now redeemed: the order was settled late, and the code may pass its limit")]
    private static partial void LogRedeemedLate(ILogger logger, Guid redemptionId, Guid orderId);

    [LoggerMessage(Level = LogLevel.Error, EventName = "PromoRedemptionUnknown", Message = "Order {OrderId} was settled with promo redemption {RedemptionId}, which does not exist for it")]
    private static partial void LogUnknown(ILogger logger, Guid redemptionId, Guid orderId);
}
