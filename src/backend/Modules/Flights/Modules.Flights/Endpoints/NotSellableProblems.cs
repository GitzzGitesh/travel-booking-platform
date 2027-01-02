using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.Modules.Flights.Application;

namespace TravelBooking.Modules.Flights.Endpoints;

/// <summary>F-160 and F-161: the same type and words at search, selection and the price check (Orders repeats them at checkout).</summary>
internal static class NotSellableProblems
{
    public static ProblemHttpResult For(NotSellable reason) => reason switch
    {
        NotSellable.DepartsTooSoon => Problem("departure-too-soon",
            $"Flights can be booked up to {BookingWindow.MinimumBeforeDeparture.TotalHours:0} hours before departure. Please choose a later flight."),
        NotSellable.ReturnTooSoon => Problem("return-too-soon",
            $"The return must leave at least {BookingWindow.MinimumBetweenJourneys.TotalHours:0} hours after the outbound flight lands. Please choose a later return."),
        _ => throw new InvalidOperationException($"Unhandled reason {reason}."),
    };

    private static ProblemHttpResult Problem(string type, string title) =>
        TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, type: type, title: title);
}
