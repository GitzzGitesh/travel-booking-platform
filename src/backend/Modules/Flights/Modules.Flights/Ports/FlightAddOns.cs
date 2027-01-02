using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Flights.Ports;

/// <summary>
/// What can be added to one offer (ADR 0061), as its supplier states it: seats and meals flight by flight, bags per
/// journey, and insurance for the trip. Anything the supplier does not sell is empty or null. Every price is in the offer's
/// currency; zero means the fare already includes it.
/// </summary>
/// <param name="Flights">The offer's flights that offer a seat map or meals.</param>
/// <param name="Bags">The extra baggage of each journey (the outbound, the return).</param>
public sealed record FlightAddOns(IReadOnlyList<FlightSegmentAddOns> Flights, IReadOnlyList<FlightSliceBags> Bags, TravelInsurance? Insurance)
{
    public static readonly FlightAddOns None = new([], [], null);
}

/// <param name="Slice">The journey, from zero: the outbound, then the return.</param>
/// <param name="Segment">The flight within that journey, from zero.</param>
/// <param name="MealsPerTraveller">At most this many meals for one traveller on this flight.</param>
public sealed record FlightSegmentAddOns(int Slice, int Segment, SeatMap? SeatMap, IReadOnlyList<MealOption> Meals, int MealsPerTraveller);

/// <param name="Columns">Seat letters from left to right; an empty entry is an aisle ("A", "B", "C", "", "D", "E", "F").</param>
public sealed record SeatMap(string? Aircraft, IReadOnlyList<string> Columns, IReadOnlyList<SeatRow> Rows);

/// <param name="Seats">Only the seats that exist: a gap in the row is left out.</param>
public sealed record SeatRow(int Number, IReadOnlyList<Seat> Seats);

public enum SeatKind
{
    Standard,
    ExtraLegroom,
}

/// <param name="Price">Null when the seat is not available.</param>
/// <param name="AdultsOnly">Exit-row seats: never for a child.</param>
public sealed record Seat(string Column, SeatKind Kind, bool Available, Money? Price, bool AdultsOnly = false);

public enum MealDiet
{
    Vegetarian,
    NonVegetarian,
}

/// <param name="Code">The IATA special-meal code where there is one (VGML, HNML), otherwise the supplier's own.</param>
public sealed record MealOption(string Code, string Name, string? Description, MealDiet Diet, Money Price);

/// <param name="Options">One of these per traveller.</param>
public sealed record FlightSliceBags(int Slice, IReadOnlyList<BagOption> Options);

public sealed record BagOption(string Code, int WeightKg, Money Price);

/// <summary>One policy for every traveller on the trip, or none.</summary>
public sealed record TravelInsurance(string Name, IReadOnlyList<string> Benefits, Money PricePerTraveller);
