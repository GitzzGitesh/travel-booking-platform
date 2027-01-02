using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Endpoints;

/// <summary>The add-ons of a selected flight, and the price of the customer's choices (ADR 0061). Reads: nothing is stored or charged.</summary>
internal static class FlightAddOnsEndpoints
{
    public static async Task<Results<Ok<FlightAddOnsResponse>, ProblemHttpResult>> List(
        Guid selectedOfferId, FlightAddOnsHandler handler, HttpContext http, CancellationToken cancellationToken)
    {
        var caller = await http.AuthenticateOptionalCustomerAsync();
        if (caller.IsRejected)
        {
            return SelectedOfferProblems.Unauthorized();
        }

        var result = await handler.ListAsync(selectedOfferId, caller.CustomerId, cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(FlightAddOnsResponse.From(result.Value)) : SelectedOfferProblems.For(result.Error);
    }

    public static async Task<Results<Ok<FlightAddOnQuoteResponse>, ProblemHttpResult>> Quote(
        Guid selectedOfferId, FlightAddOnChoicesRequest request, FlightAddOnsHandler handler, HttpContext http, CancellationToken cancellationToken)
    {
        var caller = await http.AuthenticateOptionalCustomerAsync();
        if (caller.IsRejected)
        {
            return SelectedOfferProblems.Unauthorized();
        }

        var result = await handler.QuoteAsync(selectedOfferId, request.ToChoices(), caller.CustomerId, cancellationToken);
        return result switch
        {
            { IsSuccess: true } => TypedResults.Ok(FlightAddOnQuoteResponse.From(result.Value)),
            { Error.Selection: { } failure } => SelectedOfferProblems.For(failure),
            _ => TypedResults.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                type: "add-on-not-available",
                title: "One of these extras is not available for this traveller. Please choose again."),
        };
    }
}

internal sealed record FlightAddOnsResponse(
    IReadOnlyList<FlightSegmentAddOnsResponse> Flights, IReadOnlyList<FlightBagsResponse> Bags, TravelInsuranceResponse? Insurance)
{
    public static FlightAddOnsResponse From(FlightAddOns addOns) => new(
        [.. addOns.Flights.Select(f => new FlightSegmentAddOnsResponse(
            f.Slice,
            f.Segment,
            f.SeatMap is { } map
                ? new SeatMapResponse(map.Aircraft, map.Columns, [.. map.Rows.Select(r => new SeatRowResponse(
                    r.Number,
                    [.. r.Seats.Select(s => new SeatResponse(s.Column, s.Kind, s.Available, From(s.Price), s.AdultsOnly))]))])
                : null,
            [.. f.Meals.Select(m => new MealOptionResponse(m.Code, m.Name, m.Description, m.Diet, MoneyResponse.From(m.Price)))],
            f.MealsPerTraveller))],
        [.. addOns.Bags.Select(b => new FlightBagsResponse(b.Slice, [.. b.Options.Select(o => new BagOptionResponse(o.Code, o.WeightKg, MoneyResponse.From(o.Price)))]))],
        addOns.Insurance is { } insurance
            ? new TravelInsuranceResponse(insurance.Name, insurance.Benefits, MoneyResponse.From(insurance.PricePerTraveller))
            : null);

    private static MoneyResponse? From(Money? price) => price is { } money ? MoneyResponse.From(money) : null;
}

/// <param name="Slice">The journey, from zero: the outbound, then the return.</param>
/// <param name="Segment">The flight within that journey, from zero.</param>
/// <param name="MealsPerTraveller">At most this many meals for one traveller on this flight.</param>
internal sealed record FlightSegmentAddOnsResponse(
    int Slice, int Segment, SeatMapResponse? SeatMap, IReadOnlyList<MealOptionResponse> Meals, int MealsPerTraveller);

/// <param name="Columns">Seat letters from left to right; an empty entry is an aisle.</param>
internal sealed record SeatMapResponse(string? Aircraft, IReadOnlyList<string> Columns, IReadOnlyList<SeatRowResponse> Rows);

internal sealed record SeatRowResponse(int Number, IReadOnlyList<SeatResponse> Seats);

/// <param name="Price">Null when the seat is taken; zero when the fare includes it.</param>
/// <param name="AdultsOnly">An exit-row seat.</param>
internal sealed record SeatResponse(string Column, SeatKind Kind, bool Available, MoneyResponse? Price, bool AdultsOnly);

internal sealed record MealOptionResponse(string Code, string Name, string? Description, MealDiet Diet, MoneyResponse Price);

internal sealed record FlightBagsResponse(int Slice, IReadOnlyList<BagOptionResponse> Options);

internal sealed record BagOptionResponse(string Code, int WeightKg, MoneyResponse Price);

internal sealed record TravelInsuranceResponse(string Name, IReadOnlyList<string> Benefits, MoneyResponse PricePerTraveller);

/// <summary>
/// The customer's choices. No price: the server prices them. Travellers count from zero: adults, children, then infants.
/// Public because the .NET 10 validation source generator skips internal types (ADR 0003).
/// </summary>
public sealed class FlightAddOnChoicesRequest
{
    // 9 seated travellers on at most 8 flights, and a few meals each.
    private const int _maxChoices = 300;

    [MaxLength(_maxChoices)]
    public IReadOnlyList<SeatChoiceRequest> Seats { get; init; } = [];

    [MaxLength(_maxChoices)]
    public IReadOnlyList<MealChoiceRequest> Meals { get; init; } = [];

    [MaxLength(_maxChoices)]
    public IReadOnlyList<BagChoiceRequest> Bags { get; init; } = [];

    public bool Insurance { get; init; }

    // A list sent as null, or a null in it, is nothing chosen.
    internal AddOnChoices ToChoices() => new(
        [.. (Seats ?? []).OfType<SeatChoiceRequest>().Select(s => new SeatChoice(s.Traveller, s.Slice, s.Segment, s.Row, s.Column))],
        [.. (Meals ?? []).OfType<MealChoiceRequest>().Select(m => new MealChoice(m.Traveller, m.Slice, m.Segment, m.Code, m.Quantity))],
        [.. (Bags ?? []).OfType<BagChoiceRequest>().Select(b => new BagChoice(b.Traveller, b.Slice, b.Code))],
        Insurance);
}

public sealed record SeatChoiceRequest(int Traveller, int Slice, int Segment, int Row, string Column);

public sealed record MealChoiceRequest(int Traveller, int Slice, int Segment, string Code, int Quantity);

public sealed record BagChoiceRequest(int Traveller, int Slice, string Code);

/// <summary>The choices priced by the server, section by section, and their sum. Not part of the order's price (ADR 0061).</summary>
internal sealed record FlightAddOnQuoteResponse(MoneyResponse Seats, MoneyResponse Meals, MoneyResponse Bags, MoneyResponse Insurance, MoneyResponse Total)
{
    public static FlightAddOnQuoteResponse From(AddOnQuote quote) => new(
        MoneyResponse.From(quote.Seats),
        MoneyResponse.From(quote.Meals),
        MoneyResponse.From(quote.Bags),
        MoneyResponse.From(quote.Insurance),
        MoneyResponse.From(quote.Total));
}
