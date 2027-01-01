using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Application;

/// <summary>When a penalty period ends, on the clock at the departure airport: the fare rules count hours before departure.</summary>
internal static class FarePenaltyDeadlines
{
    /// <summary>Null for a period without an end, or when the airport's time zone is unknown.</summary>
    public static DateTime? UntilLocal(FarePenalty penalty, IReadOnlyList<FlightSlice> slices, IAirportDirectory airports)
    {
        var first = slices[0].Segments[0];
        return penalty.UntilHoursBeforeDeparture is { } hours
            && airports.Find(first.Origin) is { } airport
            && airport.ToInstant(first.DepartureLocal) is { } departs
                ? DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(departs.AddHours(-hours), TimeZoneInfo.FindSystemTimeZoneById(airport.TimeZoneId)).DateTime, DateTimeKind.Unspecified)
                : null;
    }
}
