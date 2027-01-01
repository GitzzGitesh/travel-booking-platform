using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.Modules.Flights.Application;

namespace TravelBooking.Modules.Flights.Endpoints;

internal static class SearchDateFaresEndpoint
{
    public static async Task<Results<Ok<DateFaresResponse>, ProblemHttpResult>> Handle(
        FlightSearchRequest request, SearchDateFaresHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(request.ToCriteria(), cancellationToken);
        return result.IsSuccess
            ? TypedResults.Ok(new DateFaresResponse([.. result.Value.Select(d => new DateFareResponse(d.DepartureDate, d.FromPrice is { } price ? MoneyResponse.From(price) : null))]))
            : ProviderProblems.For(result.Error.Kind);
    }
}

/// <param name="Dates">Seven departure dates in a row; empty when the supplier has no fare calendar (ADR 0056).</param>
internal sealed record DateFaresResponse(IReadOnlyList<DateFareResponse> Dates);

/// <param name="FromPrice">The lowest total for all travellers that day, an indication until searched; null when there is none.</param>
internal sealed record DateFareResponse(DateOnly DepartureDate, MoneyResponse? FromPrice);
