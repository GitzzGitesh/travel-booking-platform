using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.UnitTests;

/// <summary>F-162: the fare strip asks the supplier once for the same question, and never serves an old price of ours.</summary>
public sealed class DateFaresCacheTests
{
    private static readonly DateTimeOffset _now = new(2027, 1, 15, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(_now);
    private readonly FakeCustomerPricing _pricing = new();
    private readonly CalendarProvider _provider = new();
    private readonly SearchDateFaresHandler _handler;

    public DateFaresCacheTests() => _handler = new SearchDateFaresHandler(
        new FlightProviders([_provider]), _pricing, BookingWindowTests.At(_clock), new DateFaresCache(SearchFlightsHandlerTests.NewCache()), _clock);

    [Fact]
    public async Task F162_the_same_strip_again_makes_no_supplier_call()
    {
        var first = await Ask(Criteria());
        var second = await Ask(Criteria());

        _provider.Calls.ShouldBe(1);
        second.Value.ShouldBe(first.Value);
        first.Value.Count(day => day.FromPrice is not null).ShouldBe(7);
    }

    [Fact]
    public async Task F162_another_question_is_asked_of_the_supplier()
    {
        await Ask(Criteria());
        await Ask(Criteria(to: "CDG"));
        await Ask(Criteria(day: 21));
        await Ask(Criteria(back: 28));
        await Ask(Criteria(passengers: new PassengerMix(1, 1)));
        await Ask(Criteria(passengers: new PassengerMix(2)));
        await Ask(Criteria(cabin: CabinClass.Business));

        _provider.Calls.ShouldBe(7);
    }

    [Fact]
    public async Task F162_our_charges_are_applied_now_to_a_stored_fare()
    {
        await Ask(Criteria());
        _pricing.MarkupPerPassenger = 12m;

        var later = await Ask(Criteria());

        _provider.Calls.ShouldBe(1);
        later.Value[0].FromPrice.ShouldBe(SelectedOfferStateTests.Xts(282m));
    }

    [Fact]
    public async Task F162_a_stored_fare_is_dropped_once_its_flight_leaves_within_four_hours()
    {
        _provider.DepartsAt = new TimeOnly(13, 2); // 4 hours and 2 minutes from now, on the first day
        (await Ask(Criteria(day: 15))).Value[0].FromPrice.ShouldNotBeNull();
        _clock.Advance(TimeSpan.FromMinutes(3));

        var later = await Ask(Criteria(day: 15));

        _provider.Calls.ShouldBe(1);
        (later.Value[0].FromPrice, later.Value[1].FromPrice is null).ShouldBe((null, false));
    }

    [Fact]
    public async Task F162_a_failure_is_never_stored()
    {
        _provider.Failure = new ProviderError(ProviderErrorKind.Unavailable, "down");
        (await Ask(Criteria())).IsSuccess.ShouldBeFalse();
        _provider.Failure = null;

        (await Ask(Criteria())).IsSuccess.ShouldBeTrue();
        _provider.Calls.ShouldBe(2);
    }

    private Task<Result<IReadOnlyList<PricedDateFare>, ProviderError>> Ask(FlightSearchCriteria criteria) =>
        _handler.HandleAsync(criteria, TestContext.Current.CancellationToken);

    private static FlightSearchCriteria Criteria(string to = "JFK", int day = 20, int? back = null, PassengerMix? passengers = null, CabinClass cabin = CabinClass.Economy) =>
        new(new AirportCode("LHR"), new AirportCode(to), new DateOnly(2027, 1, day), back is { } date ? new DateOnly(2027, 1, date) : null, passengers ?? new PassengerMix(1), cabin);

    private sealed class CalendarProvider : IFlightProvider
    {
        public string Id => "stub";

        public FlightProviderCapabilities Capabilities { get; } = new(
            AdapterStage.Mock, [ProviderOperation.Search, ProviderOperation.SearchDateFares], new Dictionary<FlightCapability, CapabilityDeclaration>());

        public int Calls { get; private set; }

        public ProviderError? Failure { get; set; }

        public TimeOnly DepartsAt { get; set; } = new(18, 0);

        public Task<Result<IReadOnlyList<FlightDateFare>, ProviderError>> SearchDateFaresAsync(
            FlightSearchCriteria criteria, IReadOnlyList<DateOnly> departureDates, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Failure is { } failure
                ? Result<IReadOnlyList<FlightDateFare>, ProviderError>.Failure(failure)
                : Result<IReadOnlyList<FlightDateFare>, ProviderError>.Success([.. departureDates.Select(date => new FlightDateFare(date, Offer(criteria, date)))]));
        }

        private FlightOffer Offer(FlightSearchCriteria criteria, DateOnly date) => SelectedOfferStateTests.Current(270m, _now.AddMinutes(40)) with
        {
            Slices = [new FlightSlice([new FlightSegment("ZZ", "ZZ1", criteria.Origin, criteria.Destination, date.ToDateTime(DepartsAt), date.ToDateTime(DepartsAt).AddHours(3))])],
        };

        public Task<Result<FlightSearchResult, ProviderError>> SearchAsync(FlightSearchCriteria criteria, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<FlightOffer, ProviderError>> RevalidateAsync(ProviderOfferRef offer, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<FlightBookingConfirmation, ProviderError>> BookAsync(FlightBookingDetails request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<FlightBookingLookup, ProviderError>> RetrieveBookingAsync(ClientReference clientReference, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
