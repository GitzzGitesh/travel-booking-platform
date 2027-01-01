using System.Text.Json;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Infrastructure;

/// <summary>
/// The selected itinerary, as stored JSON. Versioned: every version ever written stays readable, because snapshots are
/// kept for booking and receipts. Each leg's operating carrier, stated duration and fare basis are optional additions to
/// version 1: omitted when not stated, and ignored by older readers, so a rollback can still read every row.
/// </summary>
internal static class SliceSnapshotJson
{
    private const int _currentVersion = 1;
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Write(IReadOnlyList<FlightSlice> slices) =>
        JsonSerializer.Serialize(
            new StoredItinerary(
                _currentVersion,
                slices.Select(slice => new StoredSlice(slice.Segments.Select(segment => new StoredSegment(
                    segment.MarketingCarrier,
                    segment.FlightNumber,
                    segment.Origin.Value,
                    segment.Destination.Value,
                    segment.DepartureLocal,
                    segment.ArrivalLocal,
                    segment.OperatingCarrier,
                    segment.Duration is { } duration ? (int)duration.TotalMinutes : null,
                    segment.FareBasis)).ToList())).ToList()),
            _options);

    public static IReadOnlyList<FlightSlice> Read(string json)
    {
        var stored = JsonSerializer.Deserialize<StoredItinerary>(json, _options)
            ?? throw new InvalidOperationException("An empty itinerary snapshot cannot be read.");
        if (stored.V != _currentVersion)
        {
            throw new InvalidOperationException($"Unsupported itinerary snapshot version {stored.V}.");
        }

        // Rows written before the optional leg facts existed read them as not stated.
        return stored.Slices.Select(slice => new FlightSlice(slice.Segments.Select(segment => new FlightSegment(
            segment.Carrier,
            segment.FlightNumber,
            new AirportCode(segment.Origin),
            new AirportCode(segment.Destination),
            DateTime.SpecifyKind(segment.DepartureLocal, DateTimeKind.Unspecified),
            DateTime.SpecifyKind(segment.ArrivalLocal, DateTimeKind.Unspecified))
        {
            OperatingCarrier = segment.OperatingCarrier,
            Duration = segment.DurationMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
            FareBasis = segment.FareBasis,
        }).ToList())).ToList();
    }

    // Local times at their airports (ADR 0010), stored without an offset.
    private sealed record StoredItinerary(int V, List<StoredSlice> Slices);

    private sealed record StoredSlice(List<StoredSegment> Segments);

    private sealed record StoredSegment(
        string Carrier,
        string FlightNumber,
        string Origin,
        string Destination,
        DateTime DepartureLocal,
        DateTime ArrivalLocal,
        string? OperatingCarrier = null,
        int? DurationMinutes = null,
        string? FareBasis = null);
}

/// <summary>
/// The fare facts of the selected offer (price breakdown, validating carrier, baggage, conditions, ticketing deadline, and
/// the fare family with its inclusions and penalties) as stored JSON, versioned like the itinerary. Money keeps its exact
/// decimal amount and currency. The fare family, inclusions and penalties are optional additions to version 1 (ADR 0056).
/// </summary>
internal static class FareSnapshotJson
{
    private const int _currentVersion = 1;
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    public static string Write(FlightFare fare) =>
        JsonSerializer.Serialize(
            new StoredFare(
                _currentVersion,
                fare.PriceBreakdown?.Passengers.Select(p => new StoredPassengerFare(
                    p.Type.ToString(), p.Count, p.BaseFare.Amount, p.TaxesAndFees.Amount, p.BaseFare.Currency.Value)).ToList(),
                fare.ValidatingCarrier,
                fare.Baggage is { } baggage ? new StoredBaggage(baggage.CheckedBags, baggage.CabinBags, baggage.CheckedBagMaxWeightKg, baggage.CabinBagMaxWeightKg) : null,
                fare.Conditions.Refund.ToString(),
                fare.Conditions.Change.ToString(),
                fare.TicketingDeadline,
                fare.Family is { } family ? new StoredFamily(family.Code, family.Name) : null,
                fare.SeatSelection is FareInclusion.NotStated ? null : fare.SeatSelection.ToString(),
                fare.Meal is FareInclusion.NotStated ? null : fare.Meal.ToString(),
                fare.Penalties.Count == 0 ? null : [.. fare.Penalties.Select(p => new StoredPenalty(
                    p.Kind.ToString(), p.UntilHoursBeforeDeparture, p.Allowance.ToString(), p.Fee?.Amount, p.Fee?.Currency.Value))]),
            _options);

    public static FlightFare Read(string json)
    {
        var stored = JsonSerializer.Deserialize<StoredFare>(json, _options)
            ?? throw new InvalidOperationException("An empty fare snapshot cannot be read.");
        if (stored.V != _currentVersion)
        {
            throw new InvalidOperationException($"Unsupported fare snapshot version {stored.V}.");
        }

        return new FlightFare
        {
            PriceBreakdown = stored.Passengers is { Count: > 0 } passengers
                ? new FlightPriceBreakdown([.. passengers.Select(p => new PassengerFare(
                    Enum.Parse<PassengerType>(p.Type),
                    p.Count,
                    new Money(p.BaseFare, new CurrencyCode(p.Currency)),
                    new Money(p.TaxesAndFees, new CurrencyCode(p.Currency))))])
                : null,
            ValidatingCarrier = stored.ValidatingCarrier,
            Baggage = stored.Baggage is { } baggage ? new BaggageAllowance(
                baggage.CheckedBags, baggage.CabinBags, baggage.CheckedBagMaxWeightKg, baggage.CabinBagMaxWeightKg) : null,
            Conditions = new FareConditions(Enum.Parse<FareAllowance>(stored.Refund), Enum.Parse<FareAllowance>(stored.Change)),
            TicketingDeadline = stored.TicketingDeadline,
            Family = stored.Family is { } family ? new FareFamily(family.Code, family.Name) : null,
            SeatSelection = Inclusion(stored.Seat),
            Meal = Inclusion(stored.Meal),
            Penalties = stored.Penalties is { Count: > 0 } penalties
                ? [.. penalties.Select(p => new FarePenalty(
                    Enum.Parse<FarePenaltyKind>(p.Kind),
                    p.UntilHours,
                    Enum.Parse<FareAllowance>(p.Allowance),
                    p is { Fee: { } fee, Currency: { } currency } ? new Money(fee, new CurrencyCode(currency)) : null))]
                : [],
        };
    }

    private static FareInclusion Inclusion(string? stored) => stored is null ? FareInclusion.NotStated : Enum.Parse<FareInclusion>(stored);

    private sealed record StoredFare(
        int V,
        List<StoredPassengerFare>? Passengers,
        string? ValidatingCarrier,
        StoredBaggage? Baggage,
        string Refund,
        string Change,
        DateTimeOffset? TicketingDeadline,
        StoredFamily? Family = null,
        string? Seat = null,
        string? Meal = null,
        List<StoredPenalty>? Penalties = null);

    private sealed record StoredFamily(string Code, string Name);

    private sealed record StoredPenalty(string Kind, int? UntilHours, string Allowance, decimal? Fee, string? Currency);

    private sealed record StoredPassengerFare(string Type, int Count, decimal BaseFare, decimal TaxesAndFees, string Currency);

    private sealed record StoredBaggage(int CheckedBags, int CabinBags, int? CheckedBagMaxWeightKg, int? CabinBagMaxWeightKg = null);
}

/// <summary>
/// Our charges on a selected offer (ADR 0038) as stored JSON, versioned like the itinerary: markup, service fee, the
/// per-passenger markups and the rule (id and version) that set them, with exact decimal amounts.
/// </summary>
internal static class ChargesSnapshotJson
{
    private const int _currentVersion = 1;
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    public static string Write(OfferCharges charges) =>
        JsonSerializer.Serialize(
            new StoredCharges(
                _currentVersion,
                charges.Currency.Value,
                charges.Markup.Amount,
                charges.ServiceFee.Amount,
                [.. charges.PerPersonMarkups.Select(m => m.Amount)],
                charges.RuleId,
                charges.RuleVersion),
            _options);

    public static OfferCharges Read(string json)
    {
        var stored = JsonSerializer.Deserialize<StoredCharges>(json, _options)
            ?? throw new InvalidOperationException("An empty charges snapshot cannot be read.");
        if (stored.V != _currentVersion)
        {
            throw new InvalidOperationException($"Unsupported charges snapshot version {stored.V}.");
        }

        var currency = new CurrencyCode(stored.Currency);
        return new OfferCharges(
            new Money(stored.Markup, currency),
            new Money(stored.ServiceFee, currency),
            [.. stored.PerPersonMarkups.Select(amount => new Money(amount, currency))],
            stored.RuleId,
            stored.RuleVersion);
    }

    private sealed record StoredCharges(int V, string Currency, decimal Markup, decimal ServiceFee, List<decimal> PerPersonMarkups, Guid? RuleId, int? RuleVersion);
}
