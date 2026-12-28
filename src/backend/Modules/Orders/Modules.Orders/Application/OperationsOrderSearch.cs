using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.Modules.Customers.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Application;

/// <summary>
/// BO-1, the operations order search: any combination of these, newest first. <paramref name="Before"/> is the cursor
/// (the last order's creation time and id). Dates are UTC days, <paramref name="To"/> included. The status is an item's.
/// <paramref name="TicketNumber"/> is normalised (<see cref="NormaliseTicketNumber"/>).
/// </summary>
internal sealed record OrderSearchCriteria(
    string? Reference, Guid? OrderId, string? TicketNumber, string? Surname, DateOnly? From, DateOnly? To,
    OrderItemStatus? ItemStatus, OrderProduct? Product, (DateTimeOffset CreatedAt, Guid Id)? Before, int Limit)
{
    /// <summary>
    /// The one form ticket numbers are compared in: without hyphens and spaces, so the printed form (999-1234567890)
    /// finds a stored 9991234567890, and the other way round.
    /// </summary>
    public static string NormaliseTicketNumber(string ticketNumber) => ticketNumber.Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
}

/// <param name="SurnameMatchesCapped">
/// The surname search stopped after <see cref="OrderSearchOptions.MaxScannedOrders"/> orders without filling the page:
/// <paramref name="ResumeAfter"/> continues it (the next cursor), and a date, a status or another term narrows it.
/// </param>
/// <param name="ResumeAfter">Where the next page starts when the search stopped before filling this one.</param>
internal sealed record OrderSearchResult(IReadOnlyList<Order> Orders, bool SurnameMatchesCapped, (DateTimeOffset CreatedAt, Guid Id)? ResumeAfter = null);

/// <summary>The operations queues' sizes (BO-1): distinct orders per queue, as each queue lists them.</summary>
internal sealed record ItemQueueCounts(int ManualReview, int PendingConfirmation, int Booking, int CancellationPending, int BookedAfterRelease);

/// <summary>The dashboard's counts: a count is null when the caller may not list that queue.</summary>
internal sealed record OperationsQueueCountsResult(
    ItemQueueCounts Items, int? OpenCancellationRequests, int? RefundsAwaitingApproval, int? OutboxDeadLetters);

internal enum OrderSearchFailure
{
    /// <summary>A search by traveller surname needs <c>customers.read</c>.</summary>
    CustomersReadRequired,
}

/// <summary>BO-1: the bounds of a search by traveller surname. Not configuration: fixed here, changed by tests only.</summary>
internal sealed class OrderSearchOptions
{
    /// <summary>Up to this many matching orders, the surname's order ids are filtered by the other criteria in one query.</summary>
    public int SurnameMatchLimit { get; set; } = 500;

    /// <summary>Beyond that, the orders matching the other criteria are checked for the surname this many at a time, newest first.</summary>
    public int ScanBatchSize { get; set; } = 500;

    /// <summary>One request checks at most this many orders, then hands back a cursor to continue from.</summary>
    public int MaxScannedOrders { get; set; } = 5000;
}

/// <summary>Read-only staff reads over the Orders schema (BO-1): the search and the queue counts.</summary>
internal interface IOrderSearchStore
{
    /// <summary>Orders matching every given criterion (but the surname); with <paramref name="orderIds"/>, only those orders.</summary>
    Task<IReadOnlyList<Order>> SearchAsync(OrderSearchCriteria criteria, IReadOnlyCollection<Guid>? orderIds, CancellationToken cancellationToken);

    /// <summary>The ids and creation times of the first <paramref name="take"/> orders matching every criterion but the surname, newest first.</summary>
    Task<IReadOnlyList<(Guid Id, DateTimeOffset CreatedAt)>> FindCandidatesAsync(OrderSearchCriteria criteria, int take, CancellationToken cancellationToken);

    Task<ItemQueueCounts> CountItemQueuesAsync(CancellationToken cancellationToken);

    Task<int> CountOpenCancellationRequestsAsync(CancellationToken cancellationToken);

    Task<int> CountRefundsAwaitingApprovalAsync(CancellationToken cancellationToken);
}

/// <summary>
/// BO-1: finds orders by what staff have in hand. A surname is looked up in Customers (ids only, never names, ADR 0002
/// query contract) and needs <c>customers.read</c>: a staff member without it is refused and a security event is logged
/// (F-92). A surname with few orders is filtered by the other criteria in one query. A common one is searched the other
/// way round, so the other criteria always apply first: the orders matching them, newest first, are checked for the
/// surname in batches, up to a bound per request, which then returns a cursor to continue. The search terms are never logged.
/// </summary>
internal sealed partial class OperationsOrderSearch(
    IOrderSearchStore store, ITravellerOrderLookup travellers, IOptions<OrderSearchOptions> options, ILogger<OperationsOrderSearch> logger)
{
    public async Task<Result<OrderSearchResult, OrderSearchFailure>> SearchAsync(
        OrderSearchCriteria criteria, string staffId, bool mayReadCustomers, CancellationToken cancellationToken)
    {
        if (criteria.Surname is not { } surname)
        {
            return Success(new OrderSearchResult(await store.SearchAsync(criteria, null, cancellationToken), false));
        }

        if (!mayReadCustomers)
        {
            LogForbidden(logger, staffId, "customers.read");
            return Result<OrderSearchResult, OrderSearchFailure>.Failure(OrderSearchFailure.CustomersReadRequired);
        }

        var bounds = options.Value;
        var matches = await travellers.FindOrderIdsBySurnameAsync(surname, bounds.SurnameMatchLimit, cancellationToken);
        if (matches.OrderIds.Count == 0)
        {
            return Success(new OrderSearchResult([], false));
        }

        if (!matches.Capped)
        {
            return Success(new OrderSearchResult(await store.SearchAsync(criteria, matches.OrderIds, cancellationToken), false));
        }

        return Success(await ScanAsync(criteria, surname, bounds, cancellationToken));
    }

    // The orders matching every other criterion, newest first from the cursor, checked for the surname a batch at a time.
    private async Task<OrderSearchResult> ScanAsync(OrderSearchCriteria criteria, string surname, OrderSearchOptions bounds, CancellationToken cancellationToken)
    {
        List<Guid> found = [];
        var position = criteria.Before;
        var scanned = 0;
        while (scanned < bounds.MaxScannedOrders)
        {
            var take = Math.Min(bounds.ScanBatchSize, bounds.MaxScannedOrders - scanned);
            var batch = await store.FindCandidatesAsync(criteria with { Before = position }, take, cancellationToken);
            if (batch.Count == 0)
            {
                return await Found(found, null);
            }

            var withSurname = await travellers.FindOrderIdsWithSurnameAsync(surname, [.. batch.Select(c => c.Id)], cancellationToken);
            foreach (var candidate in batch)
            {
                if (withSurname.Contains(candidate.Id))
                {
                    found.Add(candidate.Id);
                    if (found.Count == criteria.Limit)
                    {
                        return await Found(found, null); // a full page: its last order is the next cursor
                    }
                }
            }

            scanned += batch.Count;
            position = (batch[^1].CreatedAt, batch[^1].Id);
            if (batch.Count < take)
            {
                return await Found(found, null); // nothing older matches the other criteria
            }
        }

        return await Found(found, position); // stopped before the page was full: continue from the last order checked

        async Task<OrderSearchResult> Found(List<Guid> ids, (DateTimeOffset, Guid)? resumeAfter) =>
            new(ids.Count == 0 ? [] : await store.SearchAsync(criteria, ids, cancellationToken), resumeAfter is not null, resumeAfter);
    }

    private static Result<OrderSearchResult, OrderSearchFailure> Success(OrderSearchResult result) => Result<OrderSearchResult, OrderSearchFailure>.Success(result);

    [LoggerMessage(Level = LogLevel.Warning, EventName = "StaffAuthorizationDenied",
        Message = "Security: staff member {StaffId} was refused an order search (no {Permission})")]
    private static partial void LogForbidden(ILogger logger, string staffId, string permission);
}

/// <summary>
/// BO-1, the dashboard: the operations queues' sizes in one call. The cancellation-request, refund-approval and outbox
/// counts are given only to a caller who may list them (the permission of their list); otherwise null.
/// </summary>
internal sealed class OperationsQueueCountsQuery(IOrderSearchStore store, [FromKeyedServices(OrdersModule.OutboxKey)] IOutboxDeadLetters deadLetters)
{
    public async Task<OperationsQueueCountsResult> GetAsync(
        bool mayListCancellationRequests, bool mayListRefundApprovals, bool mayListOutbox, CancellationToken cancellationToken) =>
        new(
            await store.CountItemQueuesAsync(cancellationToken),
            mayListCancellationRequests ? await store.CountOpenCancellationRequestsAsync(cancellationToken) : null,
            mayListRefundApprovals ? await store.CountRefundsAwaitingApprovalAsync(cancellationToken) : null,
            mayListOutbox ? await deadLetters.CountAsync(cancellationToken) : null);
}
