using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Flights.Contracts;

/// <summary>
/// What was selected (and booked) for an order item, for the customer's own booking page: the flights and the passenger
/// mix. A query for Orders by the selection id it holds; non-personal facts only, never supplier tokens.
/// </summary>
public interface IFlightItineraries
{
    /// <summary>The selection's itinerary, or null when there is none.</summary>
    Task<FlightItinerary?> GetItineraryAsync(Guid selectedOfferId, CancellationToken cancellationToken);

    /// <summary>The itineraries of these selections, by selection id, in one read; a selection with none is left out.</summary>
    Task<IReadOnlyDictionary<Guid, FlightItinerary>> GetItinerariesAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken);
}

/// <param name="Legs">Outbound first, then the return for a round trip.</param>
/// <param name="Cabin">Economy, PremiumEconomy, Business or First.</param>
public sealed record FlightItinerary(IReadOnlyList<FlightItineraryLeg> Legs, string Cabin, int Adults, int Children, int Infants)
{
    /// <summary>What the selected fare includes and what changing it costs, as the supplier last stated it (ADR 0056).</summary>
    public FlightFareTerms? Fare { get; init; }
}

/// <param name="Family">The fare family's name ("Flexi"), or null.</param>
/// <param name="CheckedBags">Per traveller; null with the other baggage facts when the supplier states none.</param>
/// <param name="SeatSelection">NotStated, NotIncluded, ForAFee or Included; <paramref name="Meal"/> likewise.</param>
/// <param name="Refund">NotStated, NotAllowed, AllowedWithFee or Free; <paramref name="Change"/> likewise.</param>
public sealed record FlightFareTerms(
    string? Family, int? CheckedBags, int? CheckedBagMaxWeightKg, int? CabinBags, int? CabinBagMaxWeightKg, string SeatSelection, string Meal,
    string Refund, string Change, IReadOnlyList<FlightFarePenalty> Penalties);

/// <param name="Kind">Cancellation or Change.</param>
/// <param name="Allowance">NotAllowed, AllowedWithFee or Free.</param>
/// <param name="Fee">For all travellers together; null when nothing is charged or the amount is not stated.</param>
/// <param name="UntilHoursBeforeDeparture">Null for the last period (after departure).</param>
/// <param name="UntilLocal">The same moment as a local time at the departure airport; null when its time zone is unknown.</param>
public sealed record FlightFarePenalty(string Kind, string Allowance, Money? Fee, int? UntilHoursBeforeDeparture, DateTime? UntilLocal);

public sealed record FlightItineraryLeg(IReadOnlyList<FlightItinerarySegment> Segments);

/// <summary>
/// One flight. Departure and arrival are local times at their own airports (ADR 0010), never converted, with those
/// airports' IANA time zones when they are in the reference data (null otherwise).
/// </summary>
/// <param name="MarketingCarrierName">
/// The marketing airline's name from Flights' reference data (CUS-04), or null for an airline outside it: then the
/// <paramref name="MarketingCarrier"/> code is shown instead, never a blank.
/// </param>
public sealed record FlightItinerarySegment(
    string MarketingCarrier, string FlightNumber, string Origin, string Destination, DateTime DepartureLocal, DateTime ArrivalLocal,
    string? OriginTimeZone, string? DestinationTimeZone, string? MarketingCarrierName = null);
