using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Payments.Contracts;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Orders.Application;

internal enum PromoCodeChange
{
    Done,

    /// <summary>No such order for this customer (another customer's order is reported the same way: no IDOR).</summary>
    NotFound,
    NotAwaitingPayment,

    /// <summary>A payment attempt holds, or may hold, funds for the total as it is: the total must not change under it.</summary>
    PaymentStarted,

    /// <summary>The code gives no discount on this order: see the rejection. Nothing changed.</summary>
    Rejected,

    /// <summary>The order changed at the same time: read it again and retry.</summary>
    TryAgain,
}

internal sealed record PromoCodeResult(PromoCodeChange Change, Order? Order = null, PromoRejection? Rejection = null);

/// <summary>
/// The customer applies or removes a promo code on their own unpaid order (ADR 0054). Pricing computes the discount from the
/// server-side total and holds the use; the order keeps the discount in the item's price and on its timeline. A customer's
/// order has one item, and its discount is that item's.
/// </summary>
internal sealed class PromoCodeHandler(IOrderStore store, IPromoCodes promoCodes, IOrderPayments payments, TimeProvider timeProvider)
{
    public async Task<PromoCodeResult> ApplyAsync(Guid orderId, string customerId, string code, string? correlationId, CancellationToken cancellationToken)
    {
        if (await store.FindOwnedAsync(orderId, customerId, cancellationToken) is not { } order)
        {
            return new(PromoCodeChange.NotFound);
        }

        if (await LockedAsync(order, cancellationToken) is { } locked)
        {
            return new(locked);
        }

        var item = order.Items[0];
        var reserved = await promoCodes.ReserveAsync(Request(order, item, order.Revision, code), cancellationToken);
        if (!reserved.IsSuccess)
        {
            return new(PromoCodeChange.Rejected, Rejection: reserved.Error); // a code already applied stays
        }

        var reservation = reserved.Value;
        var context = new TransitionContext(timeProvider.GetUtcNow(), CreateOrderHandler.Actor(customerId), correlationId);
        if (!order.ApplyDiscount(item.Id, reservation.Code, reservation.RedemptionId, reservation.Discount, context).IsSuccess)
        {
            return new(PromoCodeChange.NotAwaitingPayment);
        }

        if (await store.TrySaveAsync(cancellationToken))
        {
            return new(PromoCodeChange.Done, order);
        }

        // Another request changed the order first (a double click, another tab, the expiry job).
        if (await store.FindOwnedAsync(orderId, customerId, cancellationToken) is not { } current)
        {
            return new(PromoCodeChange.NotFound);
        }

        if (current.Items[0].PromoCode is null)
        {
            // It carries no code, so the use just held is given back; if the customer applies one now, that use is newer.
            store.Publish(new OrderPromoCodeRemoved(Guid.NewGuid(), context.At, current.Id, current.Revision, correlationId), correlationId);
            await store.TrySaveAsync(cancellationToken);
            return new(PromoCodeChange.TryAgain);
        }

        return current.Items[0].PromoCode == reservation.Code && current.Items[0].Discount == reservation.Discount
            ? new(PromoCodeChange.Done, current)
            : new(PromoCodeChange.TryAgain); // checkout asks Pricing again, so order and use agree before any payment
    }

    /// <summary>The coupons this customer could apply to their unpaid order; none once it is paid or ended; null when it is not theirs.</summary>
    public async Task<IReadOnlyList<PromoOffer>?> ListOffersAsync(Guid orderId, string customerId, CancellationToken cancellationToken)
    {
        if (await store.FindOwnedAsync(orderId, customerId, cancellationToken) is not { } order)
        {
            return null;
        }

        if (order.Status is not OrderStatus.AwaitingPayment)
        {
            return [];
        }

        var item = order.Items[0];
        return await promoCodes.ListOffersAsync(
            new PromoOffersRequest(order.Id, customerId, item.Product is OrderProduct.Hotel ? PricingProduct.Hotel : PricingProduct.Flight, item.Price.BeforeDiscount), cancellationToken);
    }

    /// <summary>Done, and nothing changes, when no code is applied.</summary>
    public async Task<PromoCodeResult> RemoveAsync(Guid orderId, string customerId, string? correlationId, CancellationToken cancellationToken)
    {
        if (await store.FindOwnedAsync(orderId, customerId, cancellationToken) is not { } order)
        {
            return new(PromoCodeChange.NotFound);
        }

        if (order.Items.All(i => i.PromoCode is null))
        {
            return new(PromoCodeChange.Done, order);
        }

        if (await LockedAsync(order, cancellationToken) is { } locked)
        {
            return new(locked);
        }

        var context = new TransitionContext(timeProvider.GetUtcNow(), CreateOrderHandler.Actor(customerId), correlationId);
        foreach (var item in order.Items.Where(i => i.PromoCode is not null))
        {
            if (!order.RemoveDiscount(item.Id, "removed by the customer", context).IsSuccess)
            {
                return new(PromoCodeChange.NotAwaitingPayment);
            }
        }

        store.Publish(new OrderPromoCodeRemoved(Guid.NewGuid(), context.At, order.Id, order.Revision, correlationId), correlationId);
        return await store.TrySaveAsync(cancellationToken) ? new(PromoCodeChange.Done, order) : new(PromoCodeChange.TryAgain);
    }

    /// <param name="orderRevision">The revision the order was read at: one saved by another request meanwhile is higher.</param>
    internal static PromoReservationRequest Request(Order order, OrderItem item, int orderRevision, string code) => new(
        order.Id, orderRevision, order.CustomerId, code, item.Product is OrderProduct.Hotel ? PricingProduct.Hotel : PricingProduct.Flight, item.Price.BeforeDiscount);

    private async Task<PromoCodeChange?> LockedAsync(Order order, CancellationToken cancellationToken) =>
        order.Status is not OrderStatus.AwaitingPayment ? PromoCodeChange.NotAwaitingPayment
        : order.PaymentAuthorizationId is not null || await payments.FindLiveAsync(order.Id, cancellationToken) is not null ? PromoCodeChange.PaymentStarted
        : null;
}
