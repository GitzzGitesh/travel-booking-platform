using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TravelBooking.Modules.Customers.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>
/// BO-1: the operations search's surname step (ids from Customers, then the orders), its permission check (F-92), and a
/// common surname: the other criteria apply first, then the surname, in bounded batches with a cursor to continue.
/// </summary>
public sealed class OperationsOrderSearchTests
{
    private static readonly OrderSearchCriteria _bySurname = new(null, null, null, "Doe", null, null, null, null, null, 20);

    [Fact]
    public async Task Surname_with_no_matches_returns_empty_without_querying_orders()
    {
        var store = new FakeSearchStore([]);
        var search = Search(store, new StubLookup(new TravellerOrderMatches([], false)));

        var result = await search.SearchAsync(_bySurname, "staff-1", mayReadCustomers: true, Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Orders.ShouldBeEmpty();
        (store.Searches, store.CandidateQueries).ShouldBe((0, 0));
    }

    [Fact]
    public async Task F92_a_surname_without_customers_read_is_refused_before_any_lookup()
    {
        var store = new FakeSearchStore([]);
        var lookup = new StubLookup(new TravellerOrderMatches([Guid.NewGuid()], false));
        var search = Search(store, lookup);

        var result = await search.SearchAsync(_bySurname, "staff-1", mayReadCustomers: false, Ct);

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldBe(OrderSearchFailure.CustomersReadRequired);
        (lookup.Calls, store.Searches).ShouldBe((0, 0));
    }

    [Fact]
    public async Task A_surname_under_the_limit_filters_its_order_ids_by_the_other_criteria_in_one_query()
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var store = new FakeSearchStore([]);
        var search = Search(store, new StubLookup(new TravellerOrderMatches(ids, false)));

        var result = await search.SearchAsync(_bySurname, "staff-1", mayReadCustomers: true, Ct);

        result.Value.SurnameMatchesCapped.ShouldBeFalse();
        store.LastIds.ShouldBe(ids);
        store.CandidateQueries.ShouldBe(0);
    }

    // The fix for a common surname: matches beyond the limit no longer hide an older order that the date range selects.
    [Fact]
    public async Task A_common_surname_applies_the_other_criteria_first_so_an_older_order_is_found()
    {
        var candidates = Candidates(12); // the orders the other criteria (say, a date range) select, newest first
        var older = candidates[9].Id;
        var lookup = new StubLookup(new TravellerOrderMatches([Guid.NewGuid()], true), withSurname: [older]);
        var store = new FakeSearchStore(candidates);
        var search = Search(store, lookup, new OrderSearchOptions { SurnameMatchLimit = 1, ScanBatchSize = 5, MaxScannedOrders = 100 });

        var result = await search.SearchAsync(_bySurname, "staff-1", mayReadCustomers: true, Ct);

        store.LastIds.ShouldBe([older]);
        (result.Value.SurnameMatchesCapped, result.Value.ResumeAfter).ShouldBe((false, null)); // every candidate was checked
        store.CandidateQueries.ShouldBe(3); // 5 + 5 + 2
    }

    [Fact]
    public async Task A_full_page_stops_the_scan_and_its_last_order_is_the_cursor()
    {
        var candidates = Candidates(10);
        var lookup = new StubLookup(new TravellerOrderMatches([Guid.NewGuid()], true), withSurname: [.. candidates.Select(c => c.Id)]);
        var store = new FakeSearchStore(candidates);
        var search = Search(store, lookup, new OrderSearchOptions { SurnameMatchLimit = 1, ScanBatchSize = 4, MaxScannedOrders = 100 });

        var result = await search.SearchAsync(_bySurname with { Limit = 3 }, "staff-1", mayReadCustomers: true, Ct);

        store.LastIds.ShouldBe(candidates.Take(3).Select(c => c.Id));
        (result.Value.SurnameMatchesCapped, result.Value.ResumeAfter).ShouldBe((false, null));
        store.CandidateQueries.ShouldBe(1);
    }

    [Fact]
    public async Task The_scan_bound_reports_capped_and_resumes_after_the_last_order_checked()
    {
        var candidates = Candidates(10);
        var lookup = new StubLookup(new TravellerOrderMatches([Guid.NewGuid()], true), withSurname: [candidates[1].Id, candidates[8].Id]);
        var store = new FakeSearchStore(candidates);
        var search = Search(store, lookup, new OrderSearchOptions { SurnameMatchLimit = 1, ScanBatchSize = 3, MaxScannedOrders = 5 });

        var first = await search.SearchAsync(_bySurname, "staff-1", mayReadCustomers: true, Ct);

        store.LastIds.ShouldBe([candidates[1].Id]);
        first.Value.SurnameMatchesCapped.ShouldBeTrue();
        first.Value.ResumeAfter.ShouldBe((candidates[4].CreatedAt, candidates[4].Id)); // 3 + 2 checked, never more

        var next = await search.SearchAsync(_bySurname with { Before = first.Value.ResumeAfter }, "staff-1", mayReadCustomers: true, Ct);

        store.LastIds.ShouldBe([candidates[8].Id]);
        next.Value.ResumeAfter.ShouldBe((candidates[9].CreatedAt, candidates[9].Id)); // the bound again, at the very last order

        var last = await search.SearchAsync(_bySurname with { Before = next.Value.ResumeAfter }, "staff-1", mayReadCustomers: true, Ct);

        last.Value.Orders.ShouldBeEmpty();
        (last.Value.SurnameMatchesCapped, last.Value.ResumeAfter).ShouldBe((false, null)); // nothing older: done
    }

    private static OperationsOrderSearch Search(FakeSearchStore store, StubLookup lookup, OrderSearchOptions? options = null) =>
        new(store, lookup, Options.Create(options ?? new OrderSearchOptions()), NullLogger<OperationsOrderSearch>.Instance);

    // Distinct creation times, newest first (the order the store returns them in).
    private static List<(Guid Id, DateTimeOffset CreatedAt)> Candidates(int count) =>
        [.. Enumerable.Range(0, count).Select(i => (Guid.NewGuid(), new DateTimeOffset(2026, 3, 31, 12, 0, 0, TimeSpan.Zero).AddHours(-i)))];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class StubLookup(TravellerOrderMatches matches, IReadOnlyCollection<Guid>? withSurname = null) : ITravellerOrderLookup
    {
        public int Calls { get; private set; }

        public Task<TravellerOrderMatches> FindOrderIdsBySurnameAsync(string surname, int limit, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(matches);
        }

        public Task<IReadOnlySet<Guid>> FindOrderIdsWithSurnameAsync(string surname, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<IReadOnlySet<Guid>>(orderIds.Where(id => withSurname?.Contains(id) == true).ToHashSet());
        }
    }

    // Candidates newest first, after the cursor; the search itself records the ids it was given.
    private sealed class FakeSearchStore(List<(Guid Id, DateTimeOffset CreatedAt)> candidates) : IOrderSearchStore
    {
        public int Searches { get; private set; }

        public int CandidateQueries { get; private set; }

        public IReadOnlyCollection<Guid>? LastIds { get; private set; }

        public Task<IReadOnlyList<Order>> SearchAsync(OrderSearchCriteria criteria, IReadOnlyCollection<Guid>? orderIds, CancellationToken cancellationToken)
        {
            Searches++;
            LastIds = orderIds;
            return Task.FromResult<IReadOnlyList<Order>>([]);
        }

        public Task<IReadOnlyList<(Guid Id, DateTimeOffset CreatedAt)>> FindCandidatesAsync(OrderSearchCriteria criteria, int take, CancellationToken cancellationToken)
        {
            CandidateQueries++;
            var after = criteria.Before is { } before ? candidates.FindIndex(c => c.Id == before.Id) + 1 : 0;
            return Task.FromResult<IReadOnlyList<(Guid Id, DateTimeOffset CreatedAt)>>([.. candidates.Skip(after).Take(take)]);
        }

        public Task<ItemQueueCounts> CountItemQueuesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> CountOpenCancellationRequestsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> CountRefundsAwaitingApprovalAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
