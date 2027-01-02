using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Application;

/// <summary>Why an itinerary cannot be sold, whatever its supplier says.</summary>
internal enum NotSellable
{
    /// <summary>It leaves in less than <see cref="BookingWindow.MinimumBeforeDeparture"/>, or has left.</summary>
    DepartsTooSoon,

    /// <summary>The return leaves before the outbound lands, or less than <see cref="BookingWindow.MinimumBetweenJourneys"/> after.</summary>
    ReturnTooSoon,
}

/// <summary>
/// Which flights we sell (F-160, F-161, Q36): checked at search, selection, every price check and acceptance, order creation
/// and right before payment, because time passes between them and a supplier may return anything. Times are compared as
/// instants, through the airports' own time zones.
/// </summary>
internal sealed class BookingWindow(IAirportDirectory airports, TimeProvider timeProvider)
{
    /// <summary>The product owner's decision of 2027-01-02. Exactly this long before departure can still be booked.</summary>
    internal static readonly TimeSpan MinimumBeforeDeparture = TimeSpan.FromHours(4);

    /// <summary>Time to leave the aircraft and check in again.</summary>
    internal static readonly TimeSpan MinimumBetweenJourneys = TimeSpan.FromHours(2);

    // The zone furthest ahead of UTC: a local time read in it is the earliest instant it can be.
    private static readonly TimeSpan _furthestAhead = TimeSpan.FromHours(14);

    public NotSellable? Check(IReadOnlyList<FlightSlice> slices)
    {
        if (slices.Count == 0)
        {
            return null;
        }

        var first = slices[0].Segments[0];

        // Fails closed: for an airport whose time zone we do not know, the earliest moment it could be.
        var departs = Instant(first.Origin, first.DepartureLocal) ?? new DateTimeOffset(DateTime.SpecifyKind(first.DepartureLocal, DateTimeKind.Unspecified), _furthestAhead);
        if (departs - timeProvider.GetUtcNow() < MinimumBeforeDeparture)
        {
            return NotSellable.DepartsTooSoon;
        }

        return slices.Zip(slices.Skip(1)).Any(pair => Between(pair.First.Segments[^1], pair.Second.Segments[0]) < MinimumBetweenJourneys)
            ? NotSellable.ReturnTooSoon
            : null;
    }

    // Without both time zones the local times are compared as they are: right at one airport, and within a city.
    private TimeSpan Between(FlightSegment arriving, FlightSegment departing) =>
        Instant(arriving.Destination, arriving.ArrivalLocal) is { } lands && Instant(departing.Origin, departing.DepartureLocal) is { } leaves
            ? leaves - lands
            : departing.DepartureLocal - arriving.ArrivalLocal;

    private DateTimeOffset? Instant(AirportCode airport, DateTime local) => airports.Find(airport)?.ToInstant(local);
}
