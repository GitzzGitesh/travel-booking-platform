using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Infrastructure.ReferenceData;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.UnitTests;

/// <summary>
/// F-160 and F-161: no flight is sold less than 4 hours before it leaves, nor a return that leaves before, or less than
/// 2 hours after, the outbound lands. The moments are compared in the airports' own time zones, and at every step.
/// </summary>
public sealed class BookingWindowTests
{
    private static readonly DateTimeOffset _now = new(2027, 1, 15, 9, 0, 0, TimeSpan.Zero);

    internal static BookingWindow At(TimeProvider clock) => new(new EmbeddedAirportDirectory(), clock);

    [Theory]
    [InlineData("LHR", "2027-01-15T13:00", null)] // exactly 4 hours before
    [InlineData("LHR", "2027-01-15T12:59", NotSellable.DepartsTooSoon)]
    [InlineData("LHR", "2027-01-15T08:00", NotSellable.DepartsTooSoon)] // left an hour ago
    [InlineData("LHR", "2027-01-14T18:25", NotSellable.DepartsTooSoon)] // yesterday
    [InlineData("JFK", "2027-01-15T08:00", null)] // 13:00 UTC: the clock in London already says 9
    [InlineData("JFK", "2027-01-15T07:59", NotSellable.DepartsTooSoon)]
    [InlineData("DXB", "2027-01-15T16:59", NotSellable.DepartsTooSoon)] // 12:59 UTC: it only looks 8 hours away
    [InlineData("DXB", "2027-01-15T17:00", null)]
    [InlineData("QQQ", "2027-01-16T02:59", NotSellable.DepartsTooSoon)] // unknown zone: the earliest it can be, UTC+14
    [InlineData("QQQ", "2027-01-16T03:00", null)]
    internal void F160_a_flight_is_sold_up_to_four_hours_before_it_leaves(string origin, string departs, NotSellable? expected) =>
        Check([Leg(origin, "CDG", departs, Later(departs, 3))]).ShouldBe(expected);

    [Theory]
    [InlineData("2027-02-14T11:20", null)] // exactly 2 hours after landing
    [InlineData("2027-02-14T11:19", NotSellable.ReturnTooSoon)]
    [InlineData("2027-02-14T09:20", NotSellable.ReturnTooSoon)] // as it lands
    [InlineData("2027-02-14T07:05", NotSellable.ReturnTooSoon)] // before it lands
    [InlineData("2027-02-13T20:00", NotSellable.ReturnTooSoon)] // the day before
    [InlineData("2027-02-21T07:05", null)]
    internal void F161_a_return_leaves_at_least_two_hours_after_the_outbound_lands(string returns, NotSellable? expected)
    {
        Check([Leg("LHR", "JFK", "2027-02-14T07:05", "2027-02-14T09:20"), Leg("JFK", "LHR", returns, Later(returns, 7))]).ShouldBe(expected);
        Check([Leg("LHR", "QQQ", "2027-02-14T07:05", "2027-02-14T09:20"), Leg("QQQ", "LHR", returns, Later(returns, 7))]).ShouldBe(expected); // one airport, one clock
    }

    [Fact]
    public void F161_the_gap_runs_from_the_last_landing_and_across_time_zones()
    {
        // Out through Dublin: 2 hours after the first landing is still in the air.
        var out2 = new FlightSlice([Segment("LHR", "DUB", "2027-02-14T07:05", "2027-02-14T08:20"), Segment("DUB", "JFK", "2027-02-14T10:00", "2027-02-14T12:30")]);
        Check([out2, Leg("JFK", "LHR", "2027-02-14T14:29", "2027-02-15T02:00")]).ShouldBe(NotSellable.ReturnTooSoon);
        Check([out2, Leg("JFK", "LHR", "2027-02-14T14:30", "2027-02-15T02:00")]).ShouldBeNull();

        // Lands in Lisbon at 12:00 (UTC), returns from Paris at 14:30 (13:30 UTC): an hour and a half, whatever the clocks say.
        Check([Leg("LHR", "LIS", "2027-02-14T10:00", "2027-02-14T12:00"), Leg("CDG", "LHR", "2027-02-14T14:30", "2027-02-14T15:00")]).ShouldBe(NotSellable.ReturnTooSoon);
    }

    [Fact]
    public async Task Search_leaves_out_what_cannot_be_sold()
    {
        var clock = new FakeTimeProvider(_now);
        var early = Offer(Leg("LHR", "JFK", "2027-01-15T12:40", "2027-01-15T14:55"));
        var late = Offer(Leg("LHR", "JFK", "2027-01-15T18:25", "2027-01-15T20:40"));

        var result = await Search(clock, early, late);

        result.Value.Search.Offers.Select(o => o.Offer).ShouldBe([late]); // and so neither can be selected by its id
    }

    [Fact]
    public async Task A_search_whose_every_flight_is_refused_says_why()
    {
        var clock = new FakeTimeProvider(_now);
        var left = Offer(Leg("LHR", "JFK", "2027-01-15T07:05", "2027-01-15T09:20"));
        var impossible = Offer(Leg("LHR", "JFK", "2027-01-15T18:25", "2027-01-15T20:40"), Leg("JFK", "LHR", "2027-01-15T18:25", "2027-01-15T20:40"));

        (await Search(clock, left)).Error.ShouldBe(new SearchFlightsFailure.NothingSellable(NotSellable.DepartsTooSoon));
        (await Search(clock, left, impossible)).Error.ShouldBe(new SearchFlightsFailure.NothingSellable(NotSellable.ReturnTooSoon));
        (await Search(clock)).Value.Search.Offers.ShouldBeEmpty(); // the supplier has none: an ordinary empty result
    }

    [Fact]
    public async Task A_flight_that_came_within_four_hours_after_the_search_is_refused_at_selection_even_when_repeated()
    {
        var clock = new FakeTimeProvider(_now);
        var cache = new FlightSearchCache(SearchFlightsHandlerTests.NewCache(), NullLogger<FlightSearchCache>.Instance);
        var search = new CachedFlightSearch(Guid.NewGuid(), SelectedOfferStateTests.Criteria(), [new CachedFlightOffer(Guid.NewGuid(), Offer(Leg("LHR", "JFK", "2027-01-15T13:05", "2027-01-15T15:20")))]);
        await cache.StoreAsync(search, TimeSpan.FromMinutes(10), TestContext.Current.CancellationToken);
        var store = new Store();
        var handler = new SelectFlightOfferHandler(cache, store, new FakeCustomerPricing(), At(clock), clock);

        Task<Result<SelectedOfferResult, SelectFlightOfferFailure>> Select() =>
            handler.HandleAsync(search.SearchId, search.Offers[0].OfferId, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken);

        (await Select()).IsSuccess.ShouldBeTrue();
        clock.Advance(TimeSpan.FromMinutes(6));

        (await Select()).Error.ShouldBe(SelectFlightOfferFailure.DepartsTooSoon); // the stored selection
        store.Offer = null;
        (await Select()).Error.ShouldBe(SelectFlightOfferFailure.DepartsTooSoon); // a new one
        store.Offer.ShouldBeNull();
    }

    [Fact]
    public async Task A_selection_within_four_hours_is_refused_at_every_later_step_without_asking_the_supplier()
    {
        var clock = new FakeTimeProvider(_now);
        var (store, provider, offer) = Selected(Leg("LHR", "JFK", "2027-01-15T13:05", "2027-01-15T15:20"));
        var selections = Selections(store, provider, clock);
        (await selections.RevalidateAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
        clock.Advance(TimeSpan.FromMinutes(6));

        (await selections.GetBookableAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken)).Error.ShouldBe(FlightSelectionUnavailable.DepartsTooSoon);
        (await selections.RevalidateAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken)).Error.ShouldBe(FlightSelectionUnavailable.DepartsTooSoon);
        provider.Revalidations.ShouldBe(1);
    }

    [Fact]
    public async Task A_new_price_cannot_be_accepted_once_the_flight_is_within_four_hours()
    {
        var clock = new FakeTimeProvider(_now);
        var (store, provider, offer) = Selected(Leg("LHR", "JFK", "2027-01-15T13:05", "2027-01-15T15:20"));
        provider.Now = provider.Now with { TotalPrice = SelectedOfferStateTests.Xts(310.5m) };
        await Revalidation(store, provider, clock).HandleAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMinutes(6));

        var accepted = await new AcceptSelectedOfferPriceHandler(store, At(clock), clock)
            .HandleAsync(offer.Id, offer.PriceQuoteId!.Value, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken);

        accepted.Error.ShouldBe(new SelectedOfferFailure.CannotBeSold(NotSellable.DepartsTooSoon));
        offer.Status.ShouldBe(SelectedOfferStatus.PriceChanged);
    }

    [Fact]
    public async Task Flights_the_supplier_moved_too_close_since_the_selection_are_refused()
    {
        var clock = new FakeTimeProvider(_now);
        var (store, provider, offer) = Selected(Leg("LHR", "JFK", "2027-02-14T07:05", "2027-02-14T09:20"), Leg("JFK", "LHR", "2027-02-14T12:40", "2027-02-14T23:55"));
        provider.Now = provider.Now with { Slices = [Leg("LHR", "JFK", "2027-02-14T09:05", "2027-02-14T11:20"), offer.Slices[1]] };

        var result = await Revalidation(store, provider, clock).HandleAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken);

        result.Error.ShouldBe(new SelectedOfferFailure.CannotBeSold(NotSellable.ReturnTooSoon));
        offer.Status.ShouldBe(SelectedOfferStatus.Selected); // nothing confirmed
    }

    private static NotSellable? Check(IReadOnlyList<FlightSlice> slices) => At(new FakeTimeProvider(_now)).Check(slices);

    private static FlightSlice Leg(string from, string to, string departs, string arrives) => new([Segment(from, to, departs, arrives)]);

    private static FlightSegment Segment(string from, string to, string departs, string arrives) =>
        new("ZZ", "ZZ1", new AirportCode(from), new AirportCode(to), Local(departs), Local(arrives));

    private static DateTime Local(string value) => DateTime.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    private static string Later(string value, int hours) => Local(value).AddHours(hours).ToString("s", System.Globalization.CultureInfo.InvariantCulture);

    private static FlightOffer Offer(params FlightSlice[] slices) => SelectedOfferStateTests.Current(270m, _now.AddMinutes(40)) with { Slices = slices };

    private static Task<Result<PricedFlightSearch, SearchFlightsFailure>> Search(FakeTimeProvider clock, params FlightOffer[] offers) =>
        new SearchFlightsHandler(
            new FlightProviders([new Provider(offers)]),
            new FlightSearchCache(SearchFlightsHandlerTests.NewCache(), NullLogger<FlightSearchCache>.Instance),
            new FakeCustomerPricing(), At(clock), clock, NullLogger<SearchFlightsHandler>.Instance)
        .HandleAsync(
            new FlightSearchCriteria(new AirportCode("LHR"), new AirportCode("JFK"), new DateOnly(2027, 1, 15), null, new PassengerMix(1), CabinClass.Economy),
            TestContext.Current.CancellationToken);

    private static (Store Store, Provider Provider, SelectedOffer Offer) Selected(params FlightSlice[] slices)
    {
        var offer = SelectedOffer.Select(Guid.NewGuid(), Guid.NewGuid(), SelectedOfferStateTests.Criteria(), Offer(slices), SelectedOfferStateTests.NoCharges, _now, SelectedOfferStateTests.Customer);
        return (new Store { Offer = offer }, new Provider([Offer(slices)]), offer);
    }

    private static RevalidateSelectedOfferHandler Revalidation(Store store, Provider provider, FakeTimeProvider clock) =>
        new(store, new FlightProviders([provider]), new FakeCustomerPricing(), At(clock), clock);

    private static FlightSelections Selections(Store store, Provider provider, FakeTimeProvider clock) =>
        new(store, Revalidation(store, provider, clock), new FlightProviders([provider]), At(clock), clock);

    private sealed class Store : ISelectedOfferStore
    {
        public SelectedOffer? Offer { get; set; }

        public Task<SelectedOffer?> FindAsync(Guid searchId, Guid offerId, string? customerId, CancellationToken cancellationToken) => Task.FromResult(Offer);

        public Task<bool> TryAddAsync(SelectedOffer offer, CancellationToken cancellationToken)
        {
            Offer = offer;
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<SelectedOffer>> FindByIdsAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SelectedOffer?> FindByIdAsync(Guid selectedOfferId, CancellationToken cancellationToken) => Task.FromResult(Offer);

        public Task<SelectedOffer?> FindForUpdateAsync(Guid selectedOfferId, CancellationToken cancellationToken) => Task.FromResult(Offer);

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class Provider(IReadOnlyList<FlightOffer> offers) : IFlightProvider
    {
        public FlightProviderCapabilities Capabilities => TestCapabilities.All;

        public string Id => "stub";

        public int Revalidations { get; private set; }

        public FlightOffer Now { get; set; } = offers.Count > 0 ? offers[0] : SelectedOfferStateTests.Current(270m);

        public Task<Result<FlightSearchResult, ProviderError>> SearchAsync(FlightSearchCriteria criteria, CancellationToken cancellationToken) =>
            Task.FromResult(Result<FlightSearchResult, ProviderError>.Success(new FlightSearchResult(offers)));

        public Task<Result<FlightOffer, ProviderError>> RevalidateAsync(ProviderOfferRef offer, CancellationToken cancellationToken)
        {
            Revalidations++;
            return Task.FromResult(Result<FlightOffer, ProviderError>.Success(Now));
        }

        public Task<Result<FlightBookingConfirmation, ProviderError>> BookAsync(FlightBookingDetails request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<FlightBookingLookup, ProviderError>> RetrieveBookingAsync(ClientReference clientReference, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
