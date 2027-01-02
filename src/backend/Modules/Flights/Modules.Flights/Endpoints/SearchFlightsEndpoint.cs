using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Endpoints;

internal static class SearchFlightsEndpoint
{
    // Invalid requests never reach here: built-in validation answers them with a 400 ValidationProblem.
    public static async Task<Results<Ok<FlightSearchResponse>, ValidationProblem, ProblemHttpResult>> Handle(
        FlightSearchRequest request,
        SearchFlightsHandler handler,
        IAirportDirectory airports,
        IAirlineDirectory airlines,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(request.ToCriteria(), cancellationToken);

        if (result.IsSuccess)
        {
            return TypedResults.Ok(FlightSearchResponse.From(result.Value, airports, airlines));
        }

        return result.Error switch
        {
            SearchFlightsFailure.InvalidDates invalid => TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { [invalid.Field] = [invalid.Message] }),
            SearchFlightsFailure.NothingSellable none => NotSellableProblems.For(none.Reason),
            SearchFlightsFailure.ProviderFailed failed => ProviderProblems.For(failed.Error.Kind),
            _ => throw new InvalidOperationException($"Unhandled search failure {result.Error}."),
        };
    }
}

/// <summary>
/// Maps the provider error taxonomy to HTTP problems for a search, which is a read (provider-integration.md).
/// Stable machine-readable types (api-design rules); never supplier details.
/// </summary>
internal static class ProviderProblems
{
    public static ProblemHttpResult For(ProviderErrorKind kind) => kind switch
    {
        ProviderErrorKind.Unavailable or ProviderErrorKind.RateLimited or ProviderErrorKind.AuthFailure or ProviderErrorKind.Unknown =>
            Problem(StatusCodes.Status503ServiceUnavailable, "provider-unavailable", "Flight search is temporarily unavailable. Please try again shortly."),
        ProviderErrorKind.InvalidRequest =>
            Problem(StatusCodes.Status422UnprocessableEntity, "search-rejected", "The flight supplier could not process this search."),
        _ => Problem(StatusCodes.Status502BadGateway, "provider-error", "The flight supplier returned an unexpected response."),
    };

    private static ProblemHttpResult Problem(int status, string type, string title) =>
        TypedResults.Problem(statusCode: status, type: type, title: title);
}

/// <summary>A search's offers, selectable by <see cref="SearchId"/> plus an offer id until the offers expire (Option 2).</summary>
/// <param name="Airports">The airports the offers use that are in the reference data (others are shown by code).</param>
/// <param name="Airlines">
/// The marketing, operating and validating carriers the offers use that are in the reference data, by code (others are
/// shown by code).
/// </param>
internal sealed record FlightSearchResponse(
    Guid SearchId, IReadOnlyList<FlightOfferResponse> Offers, IReadOnlyList<AirportResponse> Airports, IReadOnlyList<AirlineResponse> Airlines)
{
    public static FlightSearchResponse From(PricedFlightSearch priced, IAirportDirectory airports, IAirlineDirectory airlines) =>
        From(priced.Search, priced.Charges, airports, airlines);

    private static FlightSearchResponse From(CachedFlightSearch search, IReadOnlyList<OfferCharges> charges, IAirportDirectory airports, IAirlineDirectory airlines) => new(
        search.SearchId,
        FlightFareOptions.Group([.. search.Offers.Select((o, i) => FlightOfferResponse.From(o.OfferId, o.Offer, charges[i], airports))]),
        search.Offers
            .SelectMany(o => o.Offer.Slices.SelectMany(slice => slice.Segments.SelectMany(s => new[] { s.Origin, s.Destination })))
            .Distinct()
            .Select(airports.Find)
            .OfType<Airport>()
            .OrderBy(a => a.Code.Value, StringComparer.Ordinal)
            .Select(AirportResponse.From)
            .ToList(),
        search.Offers
            .SelectMany(o => o.Offer.Slices
                .SelectMany(slice => slice.Segments.SelectMany(s => new[] { s.MarketingCarrier, s.OperatingCarrier }))
                .Append(o.Offer.Fare.ValidatingCarrier))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Select(airlines.Find)
            .OfType<Airline>()
            .OrderBy(a => a.Code, StringComparer.Ordinal)
            .Select(a => new AirlineResponse(a.Code, a.Name))
            .ToList());
}

/// <param name="Code">The IATA airline designator, as on the offers.</param>
internal sealed record AirlineResponse(string Code, string Name);

/// <summary>
/// An offer as shown to the customer, with OUR opaque offer id: the adapter's offer token is never exposed.
/// </summary>
/// <param name="TotalPrice">What the customer pays: the fare (our markup included) plus <paramref name="ServiceFee"/> (ADR 0038).</param>
/// <param name="ServiceFee">Our service fee, included in <paramref name="TotalPrice"/>; zero when none applies.</param>
internal sealed record FlightOfferResponse(
    Guid OfferId, MoneyResponse TotalPrice, DateTimeOffset ExpiresAt, IReadOnlyList<FlightSliceResponse> Slices, FlightFareResponse Fare, MoneyResponse ServiceFee)
{
    /// <summary>
    /// The same flights at each fare family sold on them, this one included, lowest total first (ADR 0056). Each is an
    /// offer of this search, selected by its own id. Empty when the supplier sells no fare families.
    /// </summary>
    public IReadOnlyList<FareOptionResponse> FareOptions { get; init; } = [];

    public static FlightOfferResponse From(Guid offerId, FlightOffer offer, OfferCharges charges, IAirportDirectory airports) => new(
        offerId,
        MoneyResponse.From(charges.AddedTo(offer.TotalPrice)),
        offer.ExpiresAt,
        FlightSliceResponse.From(offer.Slices, airports),
        FlightFareResponse.From(offer.Fare, charges, offer.Slices, airports),
        MoneyResponse.From(charges.ServiceFee));
}

/// <summary>One fare family of a flight (ADR 0056), with what the customer pays for it in <paramref name="TotalPrice"/>.</summary>
internal sealed record FareOptionResponse(Guid OfferId, MoneyResponse TotalPrice, MoneyResponse ServiceFee, FlightFareResponse Fare);

/// <summary>
/// Suppliers return one offer per flight and fare family; the customer chooses a flight, then its fare. The offers for the
/// very same flights become one, at their lowest total, holding every family as an option.
/// </summary>
internal static class FlightFareOptions
{
    public static IReadOnlyList<FlightOfferResponse> Group(IReadOnlyList<FlightOfferResponse> offers) =>
    [
        .. offers.GroupBy(o => o.Fare.Family is null ? o.OfferId.ToString() : Flights(o)).Select(group =>
        {
            // One currency per supplier answer; compared as money, never as text.
            var options = group.OrderBy(o => decimal.Parse(o.TotalPrice.Amount, CultureInfo.InvariantCulture)).ToList();
            return options[0].Fare.Family is null ? options[0] : options[0] with
            {
                FareOptions = [.. options.Select(o => new FareOptionResponse(o.OfferId, o.TotalPrice, o.ServiceFee, o.Fare))],
            };
        }),
    ];

    private static string Flights(FlightOfferResponse offer) => string.Join('|', offer.Slices.Select(slice =>
        string.Join(',', slice.Segments.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.MarketingCarrier}{s.FlightNumber}{s.Origin}{s.Destination}{s.DepartureLocal:s}")))));
}

/// <summary>
/// What the supplier states about the fare; "NotStated" and null mean it did not say. The price breakdown is the
/// customer's: each base fare includes our markup (never shown on its own, ADR 0038), taxes and fees are the supplier's,
/// and together they are the total less the service fee.
/// </summary>
internal sealed record FlightFareResponse(
    FlightPriceBreakdownResponse? PriceBreakdown,
    string? ValidatingCarrier,
    BaggageAllowanceResponse? Baggage,
    FareAllowance Refund,
    FareAllowance Change,
    DateTimeOffset? TicketingDeadline)
{
    /// <summary>The fare family's name ("Flexi"); null when the supplier sells none (ADR 0056).</summary>
    public string? Family { get; init; }

    public FareInclusion SeatSelection { get; init; }

    public FareInclusion Meal { get; init; }

    /// <summary>
    /// What the airline keeps for a cancellation or a change, period by period (ADR 0056); empty when it does not state
    /// amounts. The airline's rules: our service fee is not part of them.
    /// </summary>
    public IReadOnlyList<FarePenaltyResponse> Penalties { get; init; } = [];

    /// <param name="charges">Our charges on the price <paramref name="fare"/> describes.</param>
    public static FlightFareResponse From(FlightFare fare, OfferCharges charges, IReadOnlyList<FlightSlice> slices, IAirportDirectory airports) => new(
        fare.PriceBreakdown is { } breakdown ? FlightPriceBreakdownResponse.From(breakdown, charges) : null,
        fare.ValidatingCarrier,
        fare.Baggage is { } baggage ? new BaggageAllowanceResponse(baggage.CheckedBags, baggage.CabinBags, baggage.CheckedBagMaxWeightKg, baggage.CabinBagMaxWeightKg) : null,
        fare.Conditions.Refund,
        fare.Conditions.Change,
        fare.TicketingDeadline)
    {
        Family = fare.Family?.Name,
        SeatSelection = fare.SeatSelection,
        Meal = fare.Meal,
        Penalties = [.. fare.Penalties.Select(p => new FarePenaltyResponse(
            p.Kind, p.Allowance, p.Fee is { } fee ? MoneyResponse.From(fee) : null, p.UntilHoursBeforeDeparture, FarePenaltyDeadlines.UntilLocal(p, slices, airports)))],
    };
}

/// <param name="Fee">For all travellers together; null when nothing is charged or the amount is not stated.</param>
/// <param name="UntilHoursBeforeDeparture">The period ends this many hours before departure; null for the last one (after departure).</param>
/// <param name="UntilLocal">The same moment as a local time at the departure airport; null when its time zone is unknown.</param>
internal sealed record FarePenaltyResponse(FarePenaltyKind Kind, FareAllowance Allowance, MoneyResponse? Fee, int? UntilHoursBeforeDeparture, DateTime? UntilLocal);

/// <param name="Passengers">Per passenger type; each fare is per passenger.</param>
internal sealed record FlightPriceBreakdownResponse(MoneyResponse BaseFare, MoneyResponse TaxesAndFees, IReadOnlyList<PassengerFareResponse> Passengers)
{
    /// <summary>
    /// The breakdown with each passenger's markup folded into their base fare. Null (not shown) when the markup cannot be
    /// attributed per passenger (it was priced on the total): a breakdown is never shown that does not add up.
    /// </summary>
    public static FlightPriceBreakdownResponse? From(FlightPriceBreakdown breakdown, OfferCharges charges)
    {
        var currency = breakdown.Passengers[0].BaseFare.Currency;
        IReadOnlyList<Money>? markups = charges.PerPersonMarkups.Count == breakdown.Passengers.Count
            ? charges.PerPersonMarkups
            : charges.Markup.Amount == 0 ? [.. breakdown.Passengers.Select(_ => new Money(0m, currency))] : null;
        if (markups is null || charges.Currency != currency)
        {
            return null;
        }

        var passengers = breakdown.Passengers.Select((p, i) => (Fare: p, BaseFare: p.BaseFare + markups[i])).ToList();
        var baseFare = new Money(passengers.Sum(p => p.BaseFare.Amount * p.Fare.Count), currency);
        if (baseFare + breakdown.TaxesAndFees != breakdown.Total + charges.Markup)
        {
            return null;
        }

        return new(
            MoneyResponse.From(baseFare),
            MoneyResponse.From(breakdown.TaxesAndFees),
            [.. passengers.Select(p => new PassengerFareResponse(p.Fare.Type, p.Fare.Count, MoneyResponse.From(p.BaseFare), MoneyResponse.From(p.Fare.TaxesAndFees)))]);
    }
}

internal sealed record PassengerFareResponse(PassengerType Type, int Count, MoneyResponse BaseFare, MoneyResponse TaxesAndFees);

/// <param name="CheckedBagMaxWeightKg">Per checked bag, when the supplier states a limit.</param>
/// <param name="CabinBagMaxWeightKg">Per cabin bag, likewise.</param>
internal sealed record BaggageAllowanceResponse(int CheckedBags, int CabinBags, int? CheckedBagMaxWeightKg, int? CabinBagMaxWeightKg);

/// <param name="TimeZone">The IANA time zone the airport's local times are in.</param>
internal sealed record AirportResponse(string Code, string Name, string CityName, string CountryCode, string TimeZone)
{
    public static AirportResponse From(Airport airport) => new(airport.Code.Value, airport.Name, airport.CityName, airport.CountryCode, airport.TimeZoneId);
}

/// <summary>Money in JSON: the amount is a string to avoid float precision loss (api-design rules).</summary>
internal sealed record MoneyResponse(string Amount, string Currency)
{
    public static MoneyResponse From(Money money) => new(money.Amount.ToString(CultureInfo.InvariantCulture), money.Currency.Value);
}

/// <param name="DurationMinutes">
/// The journey time, connections included: a nonstop's flying time, otherwise first departure to last arrival in the
/// airports' zones. Null when it cannot be known (an airport outside the reference data).
/// </param>
internal sealed record FlightSliceResponse(IReadOnlyList<FlightSegmentResponse> Segments, int? DurationMinutes)
{
    public static IReadOnlyList<FlightSliceResponse> From(IReadOnlyList<FlightSlice> slices, IAirportDirectory airports) =>
        slices.Select(slice => new FlightSliceResponse(
            slice.Segments.Select(s => FlightSegmentResponse.From(s, airports)).ToList(),
            airports.JourneyDurationOf(slice) is { } duration ? (int)duration.TotalMinutes : null)).ToList();
}

/// <summary>
/// Departure and arrival are local times at the origin and destination airports (ADR 0010), with those airports' IANA time
/// zones when they are in the reference data (null otherwise). The flying time is the supplier's, or computed from the zones.
/// </summary>
internal sealed record FlightSegmentResponse(
    string MarketingCarrier,
    string FlightNumber,
    string Origin,
    string Destination,
    DateTime DepartureLocal,
    DateTime ArrivalLocal,
    string? OperatingCarrier,
    int? DurationMinutes,
    string? OriginTimeZone,
    string? DestinationTimeZone)
{
    /// <param name="airports">Gives the flying time from the airports' time zones when the supplier does not state it.</param>
    public static FlightSegmentResponse From(FlightSegment segment, IAirportDirectory airports) => new(
        segment.MarketingCarrier,
        segment.FlightNumber,
        segment.Origin.Value,
        segment.Destination.Value,
        segment.DepartureLocal,
        segment.ArrivalLocal,
        segment.OperatingCarrier,
        airports.DurationOf(segment) is { } duration ? (int)duration.TotalMinutes : null,
        airports.Find(segment.Origin)?.TimeZoneId,
        airports.Find(segment.Destination)?.TimeZoneId);
}
