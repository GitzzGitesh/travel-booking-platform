using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.Modules.Flights.Application;

namespace TravelBooking.Modules.Flights.Endpoints;

internal static class AirportLookupEndpoint
{
    /// <summary>Public reference data: the same answer for everyone, so any cache may keep it for an hour.</summary>
    public const string CacheControl = "public, max-age=3600";

    // Invalid requests never reach here: built-in validation answers them with a 400 ValidationProblem. The query is
    // what a customer typed, so it is never logged.
    public static Ok<AirportLookupResponse> Handle([AsParameters] AirportLookupRequest request, IAirportDirectory airports, HttpResponse response)
    {
        response.Headers.CacheControl = CacheControl;
        var found = airports.Search(request.Query!, request.Limit ?? AirportLookupRequest.DefaultLimit);
        return TypedResults.Ok(new AirportLookupResponse([.. found.Select(AirportResponse.From)]));
    }
}

/// <param name="Airports">Best match first; the airports of one city are adjacent. Empty when nothing matches.</param>
internal sealed record AirportLookupResponse(IReadOnlyList<AirportResponse> Airports);
