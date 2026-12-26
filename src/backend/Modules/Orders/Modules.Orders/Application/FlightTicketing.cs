using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Application;

/// <summary><c>Orders:Ticketing</c> (ADR 0036): the ticketing windows. A supplier's ADR may record wider ones.</summary>
internal sealed class TicketingOptions
{
    public const string SectionName = "Orders:Ticketing";

    /// <summary>A ticketing request still unanswered this long after it started is looked up (never sent again).</summary>
    public TimeSpan LookupAfter { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long after ticketing started a booking still unticketed proves the tickets were not issued.</summary>
    public TimeSpan NotIssuedConclusiveAfter { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How long before the supplier's ticketing deadline an untickted flight raises an alert.</summary>
    public TimeSpan WarningBefore { get; set; } = TimeSpan.FromHours(2);

    /// <summary>How long a ticketing outcome or a supplier cancellation may stay unresolved before it goes to a person.</summary>
    public TimeSpan UnresolvedAfter { get; set; } = TimeSpan.FromHours(24);
}

/// <summary>
/// Issues the tickets of booked flights and settles them (ADR 0036): Confirmed → Ticketing (saved before the call, so
/// only the request that saved it sends) → Fulfilled (then charged) or FulfilmentFailed (never charged; its booking is
/// cancelled at the supplier). An unknown outcome stays Ticketing and is settled only by a lookup by our reference,
/// never by asking again. Hotels have no ticketing: their flow is unchanged.
/// </summary>
internal sealed partial class FlightTicketing(
    IOrderStore store,
    IFlightBookings flights,
    FlightCancellations cancellations,
    TimeProvider timeProvider,
    IOptions<TicketingOptions> options,
    ILogger<FlightTicketing> logger)
{
    public const string Actor = "system:ticketing";
    private const int _saveAttempts = 3;

    /// <summary>
    /// Asks for the tickets of every booked flight of the order that awaits them (right after booking, or from the
    /// Worker for one confirmed later). Nothing is sent unless this request saved the move to Ticketing.
    /// </summary>
    public async Task<Order> IssueAsync(Order order, TransitionContext context, CancellationToken cancellationToken)
    {
        var itemIds = order.Items.Where(i => i.AwaitsTickets).Select(i => i.Id).ToList();
        if (itemIds.Count == 0)
        {
            return order;
        }

        foreach (var itemId in itemIds)
        {
            order.StartTicketing(itemId, context);
        }

        if (!await store.TrySaveAsync(cancellationToken))
        {
            // Changed at the same time: whoever saved first sends (or will look it up). Nothing is sent from here.
            return await store.FindAsync(order.Id, cancellationToken) ?? order;
        }

        var outcomes = new Dictionary<Guid, FlightTicketingResult>();
        foreach (var item in order.Items.Where(i => itemIds.Contains(i.Id) && i.Status is OrderItemStatus.Ticketing))
        {
            outcomes[item.Id] = await IssueItemAsync(order, item, context, cancellationToken);
        }

        return await SaveAsync(order, o => Apply(o, outcomes, context), context, cancellationToken);
    }

    /// <summary>
    /// The Worker's pass over one order (ADR 0036): tickets for flights confirmed after checkout, lookups for unanswered
    /// ticketing, the deadline alert and escalation, and the supplier cancellation of failed items. Never issues an item
    /// twice, and never sends a supplier cancellation that was not saved first.
    /// </summary>
    public async Task RunAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (await store.FindAsync(orderId, cancellationToken) is not { } order)
        {
            return;
        }

        var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? $"ticketing-{Guid.NewGuid():N}";
        var context = new TransitionContext(now, Actor, correlationId);

        // Flights confirmed outside checkout (reconciliation, review): only once booking is well past, so a checkout that
        // is still issuing them always wins (the save fences it anyway).
        if (order.PaymentSettlementRequestedAt is null && order.Items.Any(i => IsIssueDue(i, now)))
        {
            order = await IssueAsync(order, context, cancellationToken);
        }

        await ReconcileAsync(order, context, cancellationToken);

        // Each failed item from a fresh load, and the pass stops at the first save that loses: nothing is ever sent on
        // an order this pass could not save (a failed save leaves nothing tracked).
        foreach (var itemId in order.Items.Where(i => i.AwaitsSupplierCancel).Select(i => i.Id).ToList())
        {
            if (!await CompensateItemAsync(orderId, itemId, context, cancellationToken))
            {
                return;
            }
        }

        // Staff cancellations whose answer was lost (ADR 0037): each looked up from a fresh load, never sent blindly again.
        foreach (var itemId in order.Items.Where(i => i.Status is OrderItemStatus.CancellationPending && i.NextTicketingLookupAt <= now).Select(i => i.Id).ToList())
        {
            await cancellations.ResolveAsync(orderId, itemId, context, cancellationToken);
        }
    }

    private async Task ReconcileAsync(Order order, TransitionContext context, CancellationToken cancellationToken)
    {
        var lookups = new Dictionary<Guid, FlightBookingResult>();
        foreach (var item in order.Items.Where(i => i.Status is OrderItemStatus.Ticketing && IsLookupDue(i, context.At)))
        {
            lookups[item.Id] = await LookupAsync(order, item, cancellationToken);
        }

        if (lookups.Count == 0 && !order.Items.Any(i => NeedsDeadlineWarning(i, context.At)))
        {
            return;
        }

        await SaveAsync(order, o => ApplyLookups(o, lookups, context), context, cancellationToken);
    }

    // The supplier cancellation of a failed item (ADR 0036). Sent once per attempt, saved first; an unknown outcome is
    // looked up after LookupAfter and sent again only while the booking is still active (the port's cancel is idempotent
    // by our reference), which also voids tickets issued after the failure. Settled once: cancelled (or gone), refused
    // (an unticketed booking lapses at no cost), or unresolved after the limit (an alert). Only then is the hold
    // released, in the same save. Returns false when a save lost to a concurrent change: the caller stops.
    private async Task<bool> CompensateItemAsync(Guid orderId, Guid itemId, TransitionContext context, CancellationToken cancellationToken)
    {
        if (await store.FindAsync(orderId, cancellationToken) is not { } order
            || order.Items.SingleOrDefault(i => i.Id == itemId) is not { AwaitsSupplierCancel: true } item
            || item.NextTicketingLookupAt > context.At)
        {
            return true; // settled elsewhere, or not due (a cancellation may still be in flight)
        }

        var ticketsSeen = false;
        if (item.SupplierCancelStartedAt is not null)
        {
            var lookup = await LookupAsync(order, item, cancellationToken);
            if (lookup.Status is FlightBookingStatus.Cancelled or FlightBookingStatus.NotFound)
            {
                return await SettleAsync(order, itemId, SupplierCancelOutcome.Cancelled, "The supplier shows the booking cancelled", context, cancellationToken);
            }

            ticketsSeen = lookup is { Status: FlightBookingStatus.Booked, Ticketing: FlightTicketingStatus.Issued };
            if (ticketsSeen)
            {
                // Tickets exist although ticketing was concluded failed: never charged; the cancellation is sent again to void them.
                order.NoteFulfilment(itemId, "Alert: the supplier shows tickets issued after ticketing was concluded failed; the cancellation is sent again to void them", context);
                LogTicketsAfterFailure(logger, order.Id, itemId);
            }

            if (IsCancelUnresolved(item, context.At))
            {
                LogCancelUnresolved(logger, order.Id, itemId);
                return await SettleAsync(order, itemId, SupplierCancelOutcome.Unresolved,
                    "Alert: the supplier cancellation is still unresolved after its limit; a person checks the booking with the supplier", context, cancellationToken);
            }

            if (lookup.Status is not FlightBookingStatus.Booked)
            {
                // The lookup settled nothing: look again later, backing off (30 s, 1, 2, 4 ... up to 30 minutes).
                order.RecordTicketingLookup(itemId, context.At, context.At + Backoff(item));
                return await store.TrySaveAsync(cancellationToken);
            }
        }

        // Saved before the call, with when to look if it ends unknown: only the pass that saved it sends.
        if (!order.StartSupplierCancel(itemId, context.At + options.Value.LookupAfter, context) || !await store.TrySaveAsync(cancellationToken))
        {
            return false;
        }

        FlightCancellationResult result;
        try
        {
            result = await flights.CancelAsync(
                new CancelFlightBookingRequest(item.SelectedOfferId, order.CustomerId, item.Id.ToString(), item.ProviderId ?? string.Empty, item.SupplierLocator ?? string.Empty,
                    context.CorrelationId),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCancelCallFailed(logger, order.Id, itemId, exception.GetType().Name);
            result = new FlightCancellationResult(FlightCancellationOutcome.Unknown);
        }

        switch (result.Outcome)
        {
            case FlightCancellationOutcome.Cancelled:
                return await SettleAsync(order, itemId, SupplierCancelOutcome.Cancelled, $"Cancelled at the supplier ({result.Kind})", context, cancellationToken);
            case FlightCancellationOutcome.NotCancelled when ticketsSeen:
                // Live tickets the supplier will not cancel: a person must act now (never charged automatically).
                LogCancelUnresolved(logger, order.Id, itemId);
                return await SettleAsync(order, itemId, SupplierCancelOutcome.Unresolved,
                    "Alert: the supplier refused to cancel a booking with tickets issued after the failure; a person acts", context, cancellationToken);
            case FlightCancellationOutcome.NotCancelled:
                return await SettleAsync(order, itemId, SupplierCancelOutcome.Refused,
                    "The supplier did not cancel the booking; being unticketed, it lapses at its ticketing deadline", context, cancellationToken);
            default:
                order.NoteFulfilment(itemId, "Supplier cancellation outcome unknown; it is looked up by our reference", context);
                return await store.TrySaveAsync(cancellationToken);
        }
    }

    // Settles the item's supplier cancellation and, in the same save, the payment once nothing else is unsettled.
    private async Task<bool> SettleAsync(Order order, Guid itemId, SupplierCancelOutcome outcome, string reason, TransitionContext context, CancellationToken cancellationToken)
    {
        order.SettleSupplierCancel(itemId, outcome, reason, context);
        OrderSettlement.Publish(store, order, context);
        return await store.TrySaveAsync(cancellationToken);
    }

    // Measured from when the tickets were concluded failed, so a long ticketing never cuts the cancellation short.
    private bool IsCancelUnresolved(OrderItem item, DateTimeOffset now) =>
        item.FulfilmentFailedAt is not { } failed || now - failed >= options.Value.UnresolvedAfter;

    private bool IsIssueDue(OrderItem item, DateTimeOffset now) =>
        item.AwaitsTickets && (item.BookingStartedAt is not { } started || now - started >= options.Value.LookupAfter);

    internal static TimeSpan Backoff(OrderItem item) =>
        TimeSpan.FromSeconds(Math.Min(30 * Math.Pow(2, item.TicketingLookups), TimeSpan.FromMinutes(30).TotalSeconds));

    private async Task<FlightTicketingResult> IssueItemAsync(Order order, OrderItem item, TransitionContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await flights.IssueTicketsAsync(
                new IssueFlightTicketsRequest(item.SelectedOfferId, order.CustomerId, item.Id.ToString(), item.ProviderId ?? string.Empty, item.SupplierLocator ?? string.Empty,
                    item.SupplierPrice, context.CorrelationId), // the most the supplier may ticket for: its net price (ADR 0038)
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Flights classifies supplier failures itself; anything escaping it may still hide issued tickets: unknown.
            LogIssueCallFailed(logger, order.Id, item.Id, exception.GetType().Name);
            return new FlightTicketingResult(FlightTicketingOutcome.Unknown, []);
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

    private void Apply(Order order, IReadOnlyDictionary<Guid, FlightTicketingResult> outcomes, TransitionContext context)
    {
        foreach (var (itemId, outcome) in outcomes)
        {
            var item = order.Items.Single(i => i.Id == itemId);
            switch (outcome.Outcome)
            {
                case FlightTicketingOutcome.Issued:
                    if (!order.Fulfil(itemId, outcome.TicketNumbers, context).IsSuccess && item.Status is OrderItemStatus.FulfilmentFailed)
                    {
                        // Issued after ticketing was concluded failed meanwhile: never charged; its cancellation voids them.
                        order.NoteFulfilment(itemId, "Alert: the supplier issued tickets after ticketing was concluded failed; they are cancelled with the booking", context);
                        LogTicketsAfterFailure(logger, order.Id, itemId);
                    }

                    break;
                case FlightTicketingOutcome.NotIssued:
                    order.FailFulfilment(itemId, outcome.Detail ?? "The supplier did not issue the tickets; nothing is charged for this flight", context);
                    break;
                default:
                    if (item.Status is OrderItemStatus.Ticketing)
                    {
                        order.NoteFulfilment(itemId, "Ticketing outcome unknown; it is looked up by our reference, never sent again", context);
                    }

                    break;
            }
        }
    }

    private void ApplyLookups(Order order, IReadOnlyDictionary<Guid, FlightBookingResult> lookups, TransitionContext context)
    {
        foreach (var (itemId, lookup) in lookups)
        {
            var item = order.Items.Single(i => i.Id == itemId);
            if (item.Status is not OrderItemStatus.Ticketing)
            {
                continue; // settled meanwhile
            }

            var sinceStart = item.TicketingStartedAt is { } started ? context.At - started : TimeSpan.MaxValue;
            if (lookup is { Status: FlightBookingStatus.Booked, Ticketing: FlightTicketingStatus.Issued, TicketNumbers.Count: > 0 })
            {
                order.Fulfil(itemId, lookup.TicketNumbers, context);
            }
            else if (lookup.Status is FlightBookingStatus.Cancelled
                || (lookup.Status is FlightBookingStatus.NotFound && sinceStart >= options.Value.NotIssuedConclusiveAfter)
                || (lookup is { Status: FlightBookingStatus.Booked, Ticketing: FlightTicketingStatus.Pending } && sinceStart >= options.Value.NotIssuedConclusiveAfter))
            {
                // Cancelled, gone (lapsed), or still unticketed after the window: the tickets were not issued.
                order.FailFulfilment(itemId, $"The supplier shows no tickets issued ({lookup.Status}) after the ticketing window; nothing is charged for this flight", context);
            }
            else
            {
                if (sinceStart >= options.Value.UnresolvedAfter && order.EscalateTicketing(itemId,
                        "Alert: the ticketing outcome is still unknown after its limit; a person checks the booking with the supplier", context))
                {
                    LogTicketingUnresolved(logger, order.Id, itemId);
                }

                order.RecordTicketingLookup(itemId, context.At, context.At + Backoff(item));
            }
        }

        foreach (var item in order.Items.Where(i => NeedsDeadlineWarning(i, context.At)).ToList())
        {
            if (order.WarnTicketingDeadline(item.Id, "Alert: the supplier's ticketing deadline is near and the tickets are not issued", context))
            {
                LogDeadlineApproaching(logger, order.Id, item.Id);
            }
        }
    }

    private bool NeedsDeadlineWarning(OrderItem item, DateTimeOffset now) =>
        (item.AwaitsTickets || item.Status is OrderItemStatus.Ticketing) && item.TicketingDeadlineWarnedAt is null
        && item.TicketingDeadline is { } deadline && now >= deadline - options.Value.WarningBefore;

    private bool IsLookupDue(OrderItem item, DateTimeOffset now) =>
        (item.TicketingStartedAt is not { } started || now - started >= options.Value.LookupAfter)
        && (item.NextTicketingLookupAt is null || item.NextTicketingLookupAt <= now);

    private async Task<Order> SaveAsync(Order order, Action<Order> apply, TransitionContext context, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var before = order.Items.ToDictionary(i => i.Id, i => i.Status);
            apply(order);
            OrderSettlement.Publish(store, order, context);
            if (await store.TrySaveAsync(cancellationToken))
            {
                BookingOrchestrator.RecordOutcomes(order, before);
                return order;
            }

            // Changed at the same time: apply the same outcomes to the current order (transitions already made are no-ops).
            var current = await store.FindAsync(order.Id, cancellationToken);
            if (current is null || attempt == _saveAttempts)
            {
                LogOutcomeNotSaved(logger, order.Id);
                return current ?? order; // what is stored; unanswered items are looked up, never sent again
            }

            order = current;
        }
    }

    // Our ids only: never passenger data or supplier messages (security rules).
    [LoggerMessage(Level = LogLevel.Warning, Message = "Ticketing call for order {OrderId} item {ItemId} failed ({ExceptionType}); outcome unknown, it will be looked up, never resubmitted")]
    private static partial void LogIssueCallFailed(ILogger logger, Guid orderId, Guid itemId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Supplier cancellation call for order {OrderId} item {ItemId} failed ({ExceptionType}); outcome unknown, it will be looked up")]
    private static partial void LogCancelCallFailed(ILogger logger, Guid orderId, Guid itemId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ticketing lookup for order {OrderId} item {ItemId} failed ({ExceptionType}); it is looked up again later")]
    private static partial void LogLookupFailed(ILogger logger, Guid orderId, Guid itemId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ticketing outcomes for order {OrderId} could not be saved after concurrent changes; they will be looked up")]
    private static partial void LogOutcomeNotSaved(ILogger logger, Guid orderId);

    [LoggerMessage(Level = LogLevel.Error, EventName = "TicketingDeadlineApproaching", Message = "Alert: order {OrderId} item {ItemId} is not ticketed and the supplier's ticketing deadline is near")]
    private static partial void LogDeadlineApproaching(ILogger logger, Guid orderId, Guid itemId);

    [LoggerMessage(Level = LogLevel.Error, EventName = "TicketingUnresolved", Message = "Alert: order {OrderId} item {ItemId} ticketing outcome still unknown after its limit; manual action needed")]
    private static partial void LogTicketingUnresolved(ILogger logger, Guid orderId, Guid itemId);

    [LoggerMessage(Level = LogLevel.Error, EventName = "TicketIssuedAfterFailure", Message = "Alert: order {OrderId} item {ItemId} has tickets at the supplier after ticketing was concluded failed; manual action needed")]
    private static partial void LogTicketsAfterFailure(ILogger logger, Guid orderId, Guid itemId);

    [LoggerMessage(Level = LogLevel.Error, EventName = "SupplierCancelUnresolved", Message = "Alert: order {OrderId} item {ItemId} supplier cancellation still unresolved after its limit; manual action needed")]
    private static partial void LogCancelUnresolved(ILogger logger, Guid orderId, Guid itemId);
}

/// <summary>The ticketing job (ADR 0036): each order on the work list in its own scope, so one failure never blocks the rest.</summary>
internal sealed partial class WatchTicketingJob(
    IOrderStore store, IServiceScopeFactory scopes, TimeProvider timeProvider, IOptions<TicketingOptions> options, ILogger<WatchTicketingJob> logger) : IBackgroundJob
{
    public const string Name = "orders.watch-ticketing";
    public const int BatchSize = 50;

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var startedAt = timeProvider.GetUtcNow();
        var handled = 0;
        var windows = options.Value;
        foreach (var orderId in await store.FindTicketingWorkAsync(startedAt, startedAt - windows.LookupAfter, startedAt + windows.WarningBefore, BatchSize, cancellationToken))
        {
            if (BackgroundJobRun.IsOver(startedAt, timeProvider))
            {
                break;
            }

            handled++;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<FlightTicketing>().RunAsync(orderId, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, orderId, exception.GetType().Name);
            }
        }

        return handled;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ticketing work for order {OrderId} failed ({Error}); it stays on the work list")]
    private static partial void LogFailed(ILogger logger, Guid orderId, string error);
}
