using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Application;

internal enum CustomerQuoteOutcome
{
    Quoted,
    NotFound,

    /// <summary>No item of the order is a booking that can be cancelled now.</summary>
    NotCancellable,

    /// <summary>No item could be estimated right now (the supplier's quote, or the charge, is not available yet).</summary>
    Unavailable,
}

/// <summary>What the customer is told an item's estimate rests on (CUS-18): never the staff basis text, nor the supplier's kind.</summary>
internal enum CustomerQuoteBasis
{
    /// <summary>Nothing was charged: cancelling releases the hold, with nothing to refund.</summary>
    NothingCharged,

    /// <summary>A hotel stay, by the terms the customer agreed to: a minimum.</summary>
    HotelTerms,

    /// <summary>A flight, as its supplier quotes the cancellation now, less our fee.</summary>
    SupplierQuote,

    /// <summary>The refund is known only once the booking is cancelled.</summary>
    KnownAfterCancellation,

    /// <summary>It cannot be estimated right now; the customer may still ask to cancel.</summary>
    Unavailable,
}

/// <param name="Refund">What the customer would get back; null when it cannot be known now.</param>
/// <param name="Fee">Our cancellation fee, when one applies.</param>
internal sealed record CustomerQuoteItem(Guid ItemId, string Product, CustomerQuoteBasis Basis, Money Paid, Money? Refund, Money? Fee, bool AtLeast);

/// <param name="TotalRefund">The items' refunds added up: only when every item's refund is known, all in one currency.</param>
internal sealed record CustomerQuote(Guid OrderId, DateTimeOffset QuotedAt, IReadOnlyList<CustomerQuoteItem> Items, Money? TotalRefund);

/// <summary>
/// The customer's indicative cancellation quote for their own order (CUS-18, ADR 0037): each cancellable item through
/// <see cref="RefundQuoteQuery"/>, the same formula as the refund, reduced to what the customer may see (F-68): never the
/// supplier's refund to us (the net price, ADR 0038), our staff's basis text or the supplier's kind. Read-only, never
/// stored, and never an amount anything is charged or refunded by: staff still cancel, and the refund is computed again then.
/// </summary>
internal sealed class CustomerCancellationQuoteQuery(IOrderStore store, RefundQuoteQuery quotes, TimeProvider timeProvider)
{
    public async Task<(CustomerQuoteOutcome Outcome, CustomerQuote? Quote)> QuoteOwnedAsync(Guid orderId, string customerId, CancellationToken cancellationToken)
    {
        // The owner first: another customer's order is not found (F-60), before any supplier is asked.
        if (await store.FindOwnedAsync(orderId, customerId, cancellationToken) is not { } order)
        {
            return (CustomerQuoteOutcome.NotFound, null);
        }

        var items = new List<CustomerQuoteItem>();
        foreach (var item in order.Items)
        {
            var (outcome, quote) = await quotes.QuoteAsync(order.Id, item.Id, cancellationToken);
            if (outcome is RefundQuoteOutcome.NotCancellable or RefundQuoteOutcome.NotFound)
            {
                continue;
            }

            items.Add(outcome switch
            {
                RefundQuoteOutcome.Quoted => From(quote!),
                // Too much held elsewhere, or the charge still being taken before ticket issue (ADR 0036): an ordinary state, not an outage.
                RefundQuoteOutcome.ExceedsRefundable or RefundQuoteOutcome.CaptureInProgress =>
                    new(item.Id, item.Product.ToString(), CustomerQuoteBasis.KnownAfterCancellation, item.AgreedPrice, null, null, false),
                _ => new(item.Id, item.Product.ToString(), CustomerQuoteBasis.Unavailable, item.AgreedPrice, null, null, false), // the supplier cannot quote now
            });
        }

        if (items.Count == 0)
        {
            return (CustomerQuoteOutcome.NotCancellable, null);
        }

        if (items.All(i => i.Basis is CustomerQuoteBasis.Unavailable))
        {
            return (CustomerQuoteOutcome.Unavailable, null);
        }

        // Summed in decimal on the server, never across currencies.
        var refunds = items.Select(i => i.Refund).ToList();
        var total = refunds.All(r => r is not null) && refunds.Select(r => r!.Value.Currency).Distinct().Count() == 1
            ? new Money(refunds.Sum(r => r!.Value.Amount), refunds[0]!.Value.Currency)
            : (Money?)null;
        return (CustomerQuoteOutcome.Quoted, new CustomerQuote(order.Id, timeProvider.GetUtcNow(), items, total));
    }

    private static CustomerQuoteItem From(RefundQuote quote)
    {
        var basis = quote switch
        {
            { NeverCharged: true } => CustomerQuoteBasis.NothingCharged,
            { Refund: null } => CustomerQuoteBasis.KnownAfterCancellation,
            { Product: nameof(OrderProduct.Hotel) } => CustomerQuoteBasis.HotelTerms,
            _ => CustomerQuoteBasis.SupplierQuote,
        };
        var fee = quote is { NeverCharged: false, Fee.Amount: > 0 } ? quote.Fee : (Money?)null;
        return new CustomerQuoteItem(quote.ItemId, quote.Product, basis, quote.Paid, quote.Refund, fee, quote.AtLeast && quote.Refund is not null);
    }
}
