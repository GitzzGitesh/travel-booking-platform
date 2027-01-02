using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Hotels.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>My trips: what a page of orders booked takes one read per product, however many trips there are.</summary>
public sealed class CustomerOrderDetailsQueryTests
{
    private static readonly DateTimeOffset _now = new(2027, 1, 15, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_page_of_trips_is_described_with_one_read_per_product()
    {
        var facts = new Facts();
        Order[] orders = [Flight(), Hotel(), Flight(), Hotel(), Flight()];
        facts.Missing = orders[2].Items[0].SelectedOfferId;

        var booked = await Query(facts).DescribeAsync(orders, TestContext.Current.CancellationToken);

        (facts.FlightReads, facts.HotelReads).ShouldBe((1, 1));
        booked.Keys.ShouldBe(orders.Select(o => o.Items[0].Id), ignoreOrder: true);
        booked[orders[0].Items[0].Id].Flight!.Cabin.ShouldBe(orders[0].Items[0].SelectedOfferId.ToString()); // each trip has its own flights
        booked[orders[1].Items[0].Id].Hotel!.PropertyName.ShouldBe(orders[1].Items[0].SelectedOfferId.ToString());
        booked[orders[1].Items[0].Id].Flight.ShouldBeNull();
        booked[orders[2].Items[0].Id].ShouldBe(new BookedItemDetails(null, null)); // its selection was not found: the trip is still listed
    }

    [Fact]
    public async Task A_product_nobody_booked_is_not_read()
    {
        var facts = new Facts();

        await Query(facts).DescribeAsync([Flight()], TestContext.Current.CancellationToken);
        (await Query(facts).DescribeAsync([], TestContext.Current.CancellationToken)).ShouldBeEmpty();

        (facts.FlightReads, facts.HotelReads).ShouldBe((1, 0));
    }

    private static CustomerOrderDetailsQuery Query(Facts facts) => new(null!, null!, null!, facts, facts);

    private static readonly ItemPrice _price = ItemPrice.WithoutCharges(new Money(540m, new CurrencyCode("XTS")));

    private static TransitionContext Context => new(_now, "customer:test-customer-1", "test-trace");

    private static Order Flight() => Order.CreateForFlight("test-customer-1", $"key-{Guid.NewGuid():N}", Guid.NewGuid(), _price, _now.AddMinutes(30), null, Context);

    private static Order Hotel() => Order.CreateForHotel("test-customer-1", $"key-{Guid.NewGuid():N}", Guid.NewGuid(), _price, _now.AddMinutes(30), null, Context,
        new TravellerNeeds(1, 0, 0, false, new DateOnly(2027, 3, 1)), CancellationTerms.NonRefundable);

    private sealed class Facts : IFlightItineraries, IHotelStays
    {
        public int FlightReads { get; private set; }

        public int HotelReads { get; private set; }

        public Guid Missing { get; set; }

        public Task<IReadOnlyDictionary<Guid, FlightItinerary>> GetItinerariesAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken)
        {
            FlightReads++;
            return Task.FromResult<IReadOnlyDictionary<Guid, FlightItinerary>>(
                selectedOfferIds.Where(id => id != Missing).ToDictionary(id => id, id => new FlightItinerary([], id.ToString(), 1, 0, 0)));
        }

        public Task<IReadOnlyDictionary<Guid, HotelStay>> GetStaysAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken)
        {
            HotelReads++;
            return Task.FromResult<IReadOnlyDictionary<Guid, HotelStay>>(selectedOfferIds.ToDictionary(id => id, id => new HotelStay(
                id.ToString(), "1 Test Street", "PAR", "FR", null, "Europe/Paris", new DateOnly(2027, 2, 26), new DateOnly(2027, 3, 1), 3, "Room", "RoomOnly",
                new HotelCancellationTerms(false, null, null), false)));
        }

        public Task<FlightItinerary?> GetItineraryAsync(Guid selectedOfferId, CancellationToken cancellationToken) => throw new NotSupportedException("one at a time");

        public Task<HotelStay?> GetStayAsync(Guid selectedOfferId, CancellationToken cancellationToken) => throw new NotSupportedException("one at a time");
    }
}
