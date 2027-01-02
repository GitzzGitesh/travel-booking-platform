using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Endpoints;

internal static class SelectFlightOfferEndpoint
{
    // 201 when this request selected the offer; 200 when it was already selected (idempotent replay).
    public static async Task<Results<Created<SelectedFlightOfferResponse>, Ok<SelectedFlightOfferResponse>, ProblemHttpResult>> Handle(
        SelectFlightOfferRequest request,
        SelectFlightOfferHandler handler,
        IAirportDirectory airports,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        // Anonymous, or a signed-in customer who then owns the selection (the only one who may order it).
        var caller = await http.AuthenticateOptionalCustomerAsync();
        if (caller.IsRejected)
        {
            return SelectedOfferProblems.Unauthorized();
        }

        var result = await handler.HandleAsync(request.SearchId!.Value, request.OfferId!.Value, caller.CustomerId, cancellationToken);

        if (!result.IsSuccess)
        {
            return result.Error switch
            {
                SelectFlightOfferFailure.DepartsTooSoon => NotSellableProblems.For(NotSellable.DepartsTooSoon),
                SelectFlightOfferFailure.ReturnTooSoon => NotSellableProblems.For(NotSellable.ReturnTooSoon),
                // F-02 (failure-scenarios.md): the search or offer is no longer available; the customer searches again.
                _ => TypedResults.Problem(
                    statusCode: StatusCodes.Status422UnprocessableEntity,
                    type: "offer-expired",
                    title: "This offer is no longer available. Please search again."),
            };
        }

        var response = SelectedFlightOfferResponse.From(result.Value.Offer, airports);
        return result.Value.Created ? TypedResults.Created((string?)null, response) : TypedResults.Ok(response);
    }
}

/// <summary>
/// The stored selection. It is not a booking or a price guarantee: the price and availability are revalidated with the
/// supplier before booking. The adapter's offer token is never exposed.
/// </summary>
/// <param name="TotalPrice">The customer's agreed total (our markup and <paramref name="ServiceFee"/> included, ADR 0038).</param>
internal sealed record SelectedFlightOfferResponse(
    Guid SelectedOfferId,
    Guid SearchId,
    Guid OfferId,
    MoneyResponse TotalPrice,
    DateTimeOffset OfferExpiresAt,
    IReadOnlyList<FlightSliceResponse> Slices,
    FlightFareResponse Fare,
    MoneyResponse ServiceFee)
{
    public static SelectedFlightOfferResponse From(SelectedOffer offer, IAirportDirectory airports) => new(
        offer.Id,
        offer.SearchId,
        offer.OfferId,
        MoneyResponse.From(offer.CustomerAgreedTotal),
        offer.OfferExpiresAt,
        FlightSliceResponse.From(offer.Slices, airports),
        // The fare facts are the latest the supplier stated: after a price change they describe the quoted price.
        FlightFareResponse.From(offer.Fare, offer.QuotedCharges ?? offer.Charges, offer.Slices, airports),
        MoneyResponse.From(offer.Charges.ServiceFee));
}
