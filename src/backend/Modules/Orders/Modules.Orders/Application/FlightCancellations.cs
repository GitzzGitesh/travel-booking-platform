using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Application;

/// <summary>What a staff flight cancellation established at the supplier (ADR 0037).</summary>
internal enum SupplierCancellationResult
{
    Cancelled,
    Refused,
    Unknown,
}

/// <param name="Kind">What the supplier did (BookingCancelled, TicketsVoided, TicketsRefunded), when it says.</param>
/// <param name="SupplierRefund">What it refunds, when it says.</param>
internal sealed record SupplierCancellationAnswer(SupplierCancellationResult Result, string? Kind = null, Money? SupplierRefund = null, string? Detail = null);

/// <summary>
/// Staff flight cancellations at the supplier (ADR 0037). The item was saved as CancellationPending, with its refund case
/// awaiting the supplier, before anything is sent; only that request sends. The answer is applied in a second save:
/// cancelled (the refund is computed from what the supplier states, never typed and never a quote), refused (a ticketed
/// booking stands and the case closes; a never-ticketed one lapses), or unknown (looked up by our reference by the Worker,
/// and sent again only while the supplier shows the booking still active: its cancel is idempotent by our reference).
/// </summary>
internal sealed partial class FlightCancellations(
    IOrderStore orders,
    IRefundCaseStore cases,
    ICancellationRequestStore requests,
    IFlightBookings flights,
    IOptions<TicketingOptions> ticketing,
    IOptions<RefundOptions> refundOptions,
    ILogger<FlightCancellations> logger)
{
    public const string Actor = "system:supplier-cancel";
    public const string CancelledAction = "refunds.supplier-cancelled";
    private const int _saveAttempts = 3;

    /// <summary>
    /// Sends the cancellation of an item this request saved as CancellationPending, then applies the answer. Neither the
    /// call nor the save that follows takes the HTTP request's token: a client that goes away must not turn a definite
    /// answer into an unknown one (the supplier call keeps its own timeout).
    /// </summary>
    /// <param name="caseId">The refund case awaiting the cancellation; null for a late booking (ADR 0040), never charged, so nothing to refund.</param>
    public async Task SendAsync(Order order, Guid itemId, Guid? caseId, TransitionContext context)
    {
        var item = order.Items.Single(i => i.Id == itemId);
        var answer = await CancelAtSupplierAsync(order, item, context);
        await ApplyAsync(order.Id, itemId, caseId, answer, context, CancellationToken.None);
    }

    /// <summary>
    /// The Worker's pass over one CancellationPending item (ADR 0037), from a fresh load: a lookup by our reference after
    /// its lookup time. Cancelled settles it; an active booking is sent the cancellation again (saved first); a booking
    /// gone settles a never-ticketed flight once the not-issued window has passed; anything else backs off, with one
    /// alert after the unresolved limit (it keeps being looked up: never settled by a guess).
    /// </summary>
    public async Task ResolveAsync(Guid orderId, Guid itemId, TransitionContext context, CancellationToken cancellationToken)
    {
        if (await orders.FindAsync(orderId, cancellationToken) is not { } order
            || order.Items.SingleOrDefault(i => i.Id == itemId) is not { Status: OrderItemStatus.CancellationPending } item
            || item.NextTicketingLookupAt > context.At)
        {
            return;
        }

        var caseId = await FindCaseIdAsync(order.Id, itemId, cancellationToken);
        var lookup = await LookupAsync(order, item, cancellationToken);
        var sinceSent = item.SupplierCancelStartedAt is { } sent ? context.At - sent : TimeSpan.MaxValue;
        switch (lookup.Status)
        {
            case FlightBookingStatus.Cancelled:
                await ApplyAsync(orderId, itemId, caseId, new SupplierCancellationAnswer(SupplierCancellationResult.Cancelled, lookup.CancellationKind, lookup.SupplierRefund),
                    context, cancellationToken);
                return;
            case FlightBookingStatus.NotFound when item.NeverTicketed && sinceSent >= ticketing.Value.NotIssuedConclusiveAfter:
                // Gone and never ticketed: nothing stands, and the supplier charged nothing for it.
                await ApplyAsync(orderId, itemId, caseId, new SupplierCancellationAnswer(SupplierCancellationResult.Cancelled, "BookingCancelled", null),
                    context, cancellationToken);
                return;
            case FlightBookingStatus.Booked or FlightBookingStatus.Mismatch:
                // Still active (a live booking at another price is still a live booking): send the cancellation again,
                // backing off like any unsettled lookup, with the same one alert after the limit.
                if (lookup is { Status: FlightBookingStatus.Booked, Ticketing: FlightTicketingStatus.Issued } && order.NoteLateTickets(itemId, context))
                {
                    LogTicketsAfterCancelRequest(logger, order.Id, itemId);
                }

                EscalateIfOverdue(order, item, context);
                var next = context.At + Max(ticketing.Value.LookupAfter, FlightTicketing.Backoff(item));
                order.RecordTicketingLookup(itemId, context.At, next);
                if (!order.RetrySupplierCancellation(itemId, next,
                        "The supplier shows the booking still active: the cancellation is sent again (idempotent by our reference)", context)
                    || !await orders.TrySaveAsync(cancellationToken))
                {
                    return; // changed meanwhile: nothing is sent from here
                }

                await ApplyAsync(orderId, itemId, caseId, await CancelAtSupplierAsync(order, item, context), context, CancellationToken.None);
                return;
        }

        // Nothing settled: look again later, backing off; one alert after the limit, measured from the staff request.
        EscalateIfOverdue(order, item, context);
        order.RecordTicketingLookup(itemId, context.At, context.At + FlightTicketing.Backoff(item));
        await orders.TrySaveAsync(cancellationToken);
    }

    private void EscalateIfOverdue(Order order, OrderItem item, TransitionContext context)
    {
        if (item.CancellationRequestedAt is { } requested && context.At - requested >= ticketing.Value.UnresolvedAfter
            && order.EscalateSupplierCancellation(item.Id, "Alert: the cancellation is still unresolved after its limit; a person checks the booking with the supplier", context))
        {
            LogUnresolved(logger, order.Id, item.Id);
        }
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    /// <summary>
    /// Applies a supplier answer to the item and its case in one save, retried from a fresh load if it loses (a lost save
    /// leaves nothing tracked); every step is a no-op once applied, so a repeat or a late answer changes nothing.
    /// </summary>
    private async Task ApplyAsync(Guid orderId, Guid itemId, Guid? caseId, SupplierCancellationAnswer answer, TransitionContext context, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= _saveAttempts; attempt++)
        {
            if (await orders.FindAsync(orderId, cancellationToken) is not { } order
                || order.Items.SingleOrDefault(i => i.Id == itemId) is not { Status: OrderItemStatus.CancellationPending })
            {
                return; // settled elsewhere
            }

            var refundCase = caseId is { } id ? await cases.FindAsync(id, cancellationToken) : null;
            await ApplyAnswerAsync(order, itemId, refundCase, answer, context, cancellationToken);
            OrderSettlement.Publish(orders, order, context);
            if (await orders.TrySaveAsync(cancellationToken))
            {
                return;
            }
        }

        // The answer is lost only to concurrent changes: the item stays CancellationPending and is looked up.
        LogNotSaved(logger, orderId, itemId);
    }

    private async Task ApplyAnswerAsync(Order order, Guid itemId, RefundCase? refundCase, SupplierCancellationAnswer answer, TransitionContext context, CancellationToken cancellationToken)
    {
        switch (answer.Result)
        {
            case SupplierCancellationResult.Cancelled:
                order.ConfirmSupplierCancellation(itemId, answer.Kind, answer.SupplierRefund, context);
                await CompleteAsync(order, itemId, refundCase, context, cancellationToken);
                return;
            case SupplierCancellationResult.Refused:
                var refusedItem = order.Items.Single(i => i.Id == itemId);
                var result = order.RefuseSupplierCancellation(itemId, answer.Detail ?? "The supplier refused the cancellation",
                    context.At + Max(ticketing.Value.LookupAfter, FlightTicketing.Backoff(refusedItem)), context);
                if (result is { IsSuccess: true, Value: OrderItemStatus.Cancelled })
                {
                    await CompleteAsync(order, itemId, refundCase, context, cancellationToken, refused: true);
                    return;
                }

                if (result is { IsSuccess: true, Value: OrderItemStatus.CancellationPending })
                {
                    // Refused while late tickets stand: nothing lapses and nothing is released; a person settles it.
                    LogRefused(logger, order.Id, itemId);
                    LogUnresolved(logger, order.Id, itemId);
                    return;
                }

                if (refundCase is not null && refundCase.CloseAsRefused(Actor, "The supplier refused the cancellation; the booking stands", context.At))
                {
                    order.NoteRefund([itemId], $"Refund case {refundCase.Id:N} closed: the supplier refused the cancellation (staff may cancel at its desk and record it)", context, null);
                    orders.Audit(AuditEntry.For(new AuditSource(context.CorrelationId, null, null), context.At, Actor, RefundCaseHandler.RejectAction,
                        $"refund-case:{refundCase.Id}", nameof(RefundCaseStatus.AwaitingSupplier), $"{RefundCaseStatus.Rejected}: the supplier refused the cancellation"));
                }

                LogRefused(logger, order.Id, itemId);
                return;
            default:
                order.NoteFulfilment(itemId, "Cancellation outcome unknown; it is looked up by our reference, never sent blindly again", context);
                return;
        }
    }

    // The item is cancelled at the supplier (or, when refused, lapses unticketed): the customer is told now (no amount
    // promised), their request is answered, and the case's refund is computed when the supplier's refund is known.
    private async Task CompleteAsync(Order order, Guid itemId, RefundCase? refundCase, TransitionContext context, CancellationToken cancellationToken, bool refused = false)
    {
        var item = order.Items.Single(i => i.Id == itemId);
        if (refundCase is null && item.BookedAfterReleaseAt is not null)
        {
            // ADR 0040: a booking found after it was concluded not booked was never charged. The customer was told
            // "not booked" (or hears it when the hold is released), so no notice and no refund.
            order.NoteFulfilment(itemId, refused
                ? "Supplier refused; never ticketed, the booking lapses at its ticketing deadline; never charged; no refund due"
                : "Cancelled at the supplier; never charged; no refund due", context);
            return;
        }

        if (refundCase is null)
        {
            LogNoCase(logger, order.Id, itemId);
            return;
        }

        // The fee in force when the case was opened (stored on it), as when staff record a statement: never today's.
        var basis = RefundBasis(item, refundCase, new Money(refundCase.FeeValue, item.AgreedPrice.Currency), refundOptions.Value.RefundServiceFee);
        if (basis.Amount is { } amount && refundCase.Ready(amount, basis.SupplierRefund, SupplierReference(item), context.At))
        {
            order.NoteRefund([itemId], $"Refund case {refundCase.Id:N} {refundCase.Status}: {amount.Amount} {amount.Currency.Value} ({basis.Explanation})", context, null);
        }
        else if (basis.Amount is null)
        {
            order.NoteRefund([itemId], $"Attention: refund case {refundCase.Id:N} waits: {basis.Explanation}; record it from the supplier's statement", context, null);
            LogRefundNotStated(logger, order.Id, refundCase.Id);
        }

        orders.Publish(new OrderCancellationRecorded(Guid.NewGuid(), context.At, order.Id, refundCase.Id, refundCase.Amount, context.CorrelationId), context.CorrelationId);
        await CancellationRequestCompletion.CompleteAsync(orders, requests, order, refundCase.Id, Actor, context, cancellationToken);
        orders.Audit(AuditEntry.For(new AuditSource(context.CorrelationId, null, null), context.At, Actor, CancelledAction, $"refund-case:{refundCase.Id}",
            nameof(RefundCaseStatus.AwaitingSupplier), $"{refundCase.Status} {refundCase.Amount.Amount} {refundCase.Amount.Currency.Value} (supplier: {item.SupplierCancellationKind ?? "-"}; {basis.Explanation})"));
    }

    /// <summary>
    /// The refund for a cancelled flight (ADR 0037): nothing when nothing was charged (the hold is zero); otherwise what
    /// the supplier refunds (all of its price when it only cancelled an unticketed booking, which it never charged us for),
    /// with our markup in proportion and our service fee when it is refunded (ADR 0038), less our fee, never more than was
    /// paid or than the case holds. Null when the supplier stated no refund.
    /// </summary>
    internal static (Money? Amount, Money? SupplierRefund, string Explanation) RefundBasis(OrderItem item, RefundCase refundCase, Money fee, bool refundServiceFee)
    {
        var currency = item.AgreedPrice.Currency;
        if (refundCase.AmountValue == 0)
        {
            return (new Money(0, currency), null, "nothing was charged for this flight: nothing to refund");
        }

        decimal? supplierRefund = item.SupplierCancellationKind == "BookingCancelled" ? item.SupplierPrice.Amount : item.SupplierRefundAmount;
        if (supplierRefund is not { } stated)
        {
            return (null, null, "the supplier did not state its refund");
        }

        var amount = Math.Min(item.CustomerRefundFor(stated, fee, refundServiceFee), refundCase.AmountValue);
        var why = item.SupplierCancellationKind == "BookingCancelled"
            ? "the supplier charged nothing for the unticketed booking"
            : $"supplier refund {stated} {currency.Value}";
        return (new Money(amount, currency), new Money(stated, currency), $"{why}, fee {fee.Amount}");
    }

    private static string? SupplierReference(OrderItem item) =>
        item is { ProviderId: { } provider, SupplierLocator: { } locator } ? $"{provider}:{locator}" : null;

    private async Task<Guid?> FindCaseIdAsync(Guid orderId, Guid itemId, CancellationToken cancellationToken) =>
        (await cases.FindForOrderAsync(orderId, cancellationToken))
            .Where(c => c.Status is RefundCaseStatus.AwaitingSupplier && c.CancelledItemIds.Contains(itemId))
            .OrderByDescending(c => c.RequestedAt).FirstOrDefault()?.Id;

    private async Task<SupplierCancellationAnswer> CancelAtSupplierAsync(Order order, OrderItem item, TransitionContext context)
    {
        try
        {
            var result = await flights.CancelAsync(
                new CancelFlightBookingRequest(item.SelectedOfferId, order.CustomerId, item.Id.ToString(), item.ProviderId ?? string.Empty, item.SupplierLocator ?? string.Empty,
                    context.CorrelationId),
                CancellationToken.None);
            return result.Outcome switch
            {
                FlightCancellationOutcome.Cancelled => new SupplierCancellationAnswer(SupplierCancellationResult.Cancelled, result.Kind, result.SupplierRefund),
                FlightCancellationOutcome.NotCancelled => new SupplierCancellationAnswer(SupplierCancellationResult.Refused, Detail: result.Detail),
                _ => new SupplierCancellationAnswer(SupplierCancellationResult.Unknown),
            };
        }
        catch (Exception exception)
        {
            // Flights classifies supplier failures itself; anything escaping it may hide a cancellation: unknown.
            LogCallFailed(logger, order.Id, item.Id, exception.GetType().Name);
            return new SupplierCancellationAnswer(SupplierCancellationResult.Unknown);
        }
    }

    private async Task<FlightBookingResult> LookupAsync(Order order, OrderItem item, CancellationToken cancellationToken)
    {
        try
        {
            return await flights.ReconcileAsync(item.SelectedOfferId, order.CustomerId, item.Id.ToString(), item.SupplierPrice, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogLookupFailed(logger, order.Id, item.Id, exception.GetType().Name);
            return new FlightBookingResult(FlightBookingStatus.Unknown);
        }
    }

    // Our ids only: never passenger data or supplier messages (security rules).
    [LoggerMessage(Level = LogLevel.Warning, Message = "Cancellation call for order {OrderId} item {ItemId} failed ({ExceptionType}); outcome unknown, it will be looked up")]
    private static partial void LogCallFailed(ILogger logger, Guid orderId, Guid itemId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cancellation lookup for order {OrderId} item {ItemId} failed ({ExceptionType}); it is looked up again later")]
    private static partial void LogLookupFailed(ILogger logger, Guid orderId, Guid itemId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The cancellation answer for order {OrderId} item {ItemId} could not be saved after concurrent changes; it will be looked up")]
    private static partial void LogNotSaved(ILogger logger, Guid orderId, Guid itemId);

    [LoggerMessage(Level = LogLevel.Warning, EventName = "SupplierCancellationRefused", Message = "The supplier refused to cancel order {OrderId} item {ItemId}; the booking stands (staff may cancel at its desk)")]
    private static partial void LogRefused(ILogger logger, Guid orderId, Guid itemId);

    [LoggerMessage(Level = LogLevel.Error, EventName = "SupplierRefundNotStated", Message = "Alert: order {OrderId} was cancelled at the supplier without a stated refund; refund case {CaseId} waits for staff to record it")]
    private static partial void LogRefundNotStated(ILogger logger, Guid orderId, Guid caseId);

    [LoggerMessage(Level = LogLevel.Error, EventName = "SupplierCancelUnresolved", Message = "Alert: order {OrderId} item {ItemId} supplier cancellation still unresolved after its limit; manual action needed")]
    private static partial void LogUnresolved(ILogger logger, Guid orderId, Guid itemId);

    [LoggerMessage(Level = LogLevel.Error, EventName = "TicketIssuedAfterCancelRequest", Message = "Alert: order {OrderId} item {ItemId} has tickets at the supplier issued after its cancellation was requested; check any supplier penalty")]
    private static partial void LogTicketsAfterCancelRequest(ILogger logger, Guid orderId, Guid itemId);

    [LoggerMessage(Level = LogLevel.Error, EventName = "SupplierCancellationWithoutCase", Message = "Alert: order {OrderId} item {ItemId} was cancelled at the supplier but has no refund case awaiting it; a person checks the refund")]
    private static partial void LogNoCase(ILogger logger, Guid orderId, Guid itemId);
}

/// <summary>
/// The customer's cancellation request (ADR 0029), answered by a cancellation case once nothing of the order still stands;
/// a request withdrawn before the cancellation is flagged for a person to tell the customer.
/// </summary>
internal static class CancellationRequestCompletion
{
    public static async Task CompleteAsync(
        IOrderStore orders, ICancellationRequestStore requests, Order order, Guid caseId, string actor, TransitionContext context, CancellationToken cancellationToken)
    {
        var latest = await requests.FindLatestForOrderAsync(order.Id, cancellationToken);
        if (latest is { Status: CancellationRequestStatus.Open }
            && !order.Items.Any(i => i.Status is OrderItemStatus.Confirmed or OrderItemStatus.Fulfilled or OrderItemStatus.CancellationPending)
            && await requests.FindOpenForOrderAsync(order.Id, cancellationToken) is { } request && request.Complete(caseId, actor, context.At))
        {
            order.NoteRefund([], $"Cancellation request {request.Id:N} completed by refund case {caseId:N}", context, null);
        }
        else if (latest is { Status: CancellationRequestStatus.Open })
        {
            order.NoteRefund([], $"Cancellation request {latest.Id:N} stays open: confirmed items remain", context, null);
        }
        else if (latest is { Status: CancellationRequestStatus.Withdrawn })
        {
            order.NoteRefund([], $"Attention: the customer had withdrawn cancellation request {latest.Id:N}; confirm with them", context, null);
        }
    }
}
