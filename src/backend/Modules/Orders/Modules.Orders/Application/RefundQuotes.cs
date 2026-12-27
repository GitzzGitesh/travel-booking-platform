using Microsoft.Extensions.Options;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Payments.Contracts;

namespace TravelBooking.Modules.Orders.Application;

internal enum RefundQuoteOutcome
{
    Quoted,
    NotFound,

    /// <summary>The item is not a booking that can be cancelled now.</summary>
    NotCancellable,

    /// <summary>The supplier's quote failed for now (a read: try again).</summary>
    Unavailable,

    /// <summary>The charge is still being taken: a cancellation would be refused now too.</summary>
    CaptureInProgress,

    /// <summary>Other refunds hold what can still be refunded: a cancellation would be refused before anything is sent.</summary>
    ExceedsRefundable,
}

/// <param name="Paid">What the customer agreed to pay for the item.</param>
/// <param name="SupplierRefund">What the supplier would refund, when known (all of it for an unticketed booking).</param>
/// <param name="Refund">What the customer would get back, as the server computes it; null when it cannot be known yet.</param>
/// <param name="NeverCharged">Nothing was charged: cancelling releases the payment hold, with nothing to refund.</param>
/// <param name="AtLeast">The refund is a minimum (a hotel's agreed terms: the supplier may return more).</param>
internal sealed record RefundQuote(
    Guid ItemId, string Product, string? Kind, Money Paid, Money? SupplierRefund, Money Fee, Money? Refund, bool NeverCharged, bool AtLeast, string Basis,
    DateTimeOffset QuotedAt);

/// <summary>
/// What cancelling one booked item now would refund (CUS-18, ADR 0037), before anyone confirms: informational, never
/// stored and never used as an amount (the refund is computed again from what the supplier states when it cancels).
/// A flight is quoted by its supplier, through the same formula as the refund; a hotel stay by its agreed terms.
/// Actor-neutral, so the customer's self-service cancellation can reuse it.
/// </summary>
internal sealed class RefundQuoteQuery(
    IOrderStore orders, IRefundCaseStore cases, IOrderPayments payments, IFlightBookings flights, IOptions<RefundOptions> options, TimeProvider timeProvider)
{
    public async Task<(RefundQuoteOutcome Outcome, RefundQuote? Quote)> QuoteAsync(Guid orderId, Guid itemId, CancellationToken cancellationToken)
    {
        if (await orders.FindAsync(orderId, cancellationToken) is not { } order || order.Items.SingleOrDefault(i => i.Id == itemId) is not { } item)
        {
            return (RefundQuoteOutcome.NotFound, null);
        }

        if (item.Status is not (OrderItemStatus.Confirmed or OrderItemStatus.Fulfilled))
        {
            return (RefundQuoteOutcome.NotCancellable, null);
        }

        var now = timeProvider.GetUtcNow();
        var currency = item.AgreedPrice.Currency;
        // The same payment checks as opening the case (RefundCaseHandler), so a quote never promises what it would refuse.
        var neverCharged = order.PaymentSettlementRequestedAt is null;
        decimal? available = null;
        if (!neverCharged && await payments.FindRefundableAsync(order.Id, cancellationToken) is { } balance)
        {
            var open = (await cases.FindForOrderAsync(order.Id, cancellationToken)).Where(c => c.HoldsRefundable(now) && c.Status is not RefundCaseStatus.Refunded)
                .Sum(c => c.AmountValue);
            available = Math.Max(0, balance.Refundable.Amount - open);
        }
        else if (!neverCharged && await payments.FindLiveAsync(order.Id, cancellationToken) is not null)
        {
            return (RefundQuoteOutcome.CaptureInProgress, null);
        }
        else
        {
            neverCharged = true; // never charged, or the charge failed: nothing to refund
        }

        var fee = neverCharged || item.Product is OrderProduct.Hotel ? new Money(0, currency) : options.Value.FeeFor(currency);
        var refundServiceFee = options.Value.RefundServiceFee;
        // The most a flight's cancellation may refund (the supplier refunding all of its price), as opening the case holds it.
        if (item.Product is OrderProduct.Flight && !neverCharged && item.CustomerRefundFor(item.SupplierPrice.Amount, fee, refundServiceFee) > available)
        {
            return (RefundQuoteOutcome.ExceedsRefundable, null);
        }
        if (neverCharged)
        {
            return (RefundQuoteOutcome.Quoted, new RefundQuote(item.Id, item.Product.ToString(), null, item.AgreedPrice, null, fee, new Money(0, currency), true, false,
                "Nothing was charged for this booking: cancelling releases the payment hold", now));
        }

        if (item.Product is OrderProduct.Hotel)
        {
            var byTerms = item.CancellationTerms?.RefundOf(item.TermsRefundBase(refundServiceFee), now);
            if (byTerms > available)
            {
                return (RefundQuoteOutcome.ExceedsRefundable, null); // opening the case would refuse the terms' refund too
            }

            return (RefundQuoteOutcome.Quoted, new RefundQuote(item.Id, item.Product.ToString(), null, item.AgreedPrice, null, fee,
                byTerms is { } terms ? new Money(terms, currency) : null, false, true,
                byTerms is null ? "No terms were recorded for this booking: the supplier's refund decides" : "By the rate's agreed terms, as of now; never less than the supplier returns",
                now));
        }

        if (item.SupplierRefusedCancellation)
        {
            return (RefundQuoteOutcome.Quoted, new RefundQuote(item.Id, item.Product.ToString(), null, item.AgreedPrice, null, fee, null, false, false,
                "The supplier refused to cancel this booking: record the cancellation its desk makes", now));
        }

        var quote = await flights.QuoteCancellationAsync(
            new CancelFlightBookingRequest(item.SelectedOfferId, order.CustomerId, item.Id.ToString(), item.ProviderId ?? string.Empty, item.SupplierLocator ?? string.Empty),
            cancellationToken);
        if (quote.Outcome is FlightCancellationQuoteOutcome.Unavailable)
        {
            return (RefundQuoteOutcome.Unavailable, null);
        }

        decimal? supplierRefund = quote switch
        {
            { Outcome: FlightCancellationQuoteOutcome.Quoted, Kind: "BookingCancelled" } => item.SupplierPrice.Amount,
            { Outcome: FlightCancellationQuoteOutcome.Quoted, SupplierRefund: { } refund } when refund.Currency == currency => refund.Amount,
            _ => null,
        };
        var amount = supplierRefund is { } stated ? item.CustomerRefundFor(stated, fee, refundServiceFee) : (decimal?)null;
        var basis = quote.Outcome is FlightCancellationQuoteOutcome.NotQuotable
            ? "The supplier gives no quote: the refund is known once it cancels"
            : supplierRefund is null
            ? "The supplier states no refund amount in advance: it is known once it cancels"
            : $"As the supplier quotes it now ({quote.Kind}), less our fee; the refund is computed again from what it states when it cancels";
        return (RefundQuoteOutcome.Quoted, new RefundQuote(item.Id, item.Product.ToString(), quote.Kind, item.AgreedPrice,
            supplierRefund is { } s ? new Money(s, currency) : null, fee, amount is { } a ? new Money(a, currency) : null, false, false, basis, now));
    }
}
