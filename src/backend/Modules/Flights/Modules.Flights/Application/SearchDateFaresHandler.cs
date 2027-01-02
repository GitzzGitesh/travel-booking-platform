using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Ports;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Flights.Application;

/// <summary>One departure date with the lowest total the customer would pay, or none when nothing is offered that day.</summary>
internal sealed record PricedDateFare(DateOnly DepartureDate, Money? FromPrice);

/// <summary>
/// The fare strip above the results (ADR 0056): the lowest total on the days around the searched departure, our charges
/// included as in a search (ADR 0038). At most one supplier call, none when <see cref="DateFaresCache"/> has the answer, and
/// only to a supplier with a fare calendar; any other gives no dates, and no strip. Our charges and the booking window are
/// always applied now, never cached. An indication: choosing a date runs a full search.
/// </summary>
internal sealed class SearchDateFaresHandler(
    FlightProviders providers, ICustomerPricing pricing, BookingWindow window, DateFaresCache cache, TimeProvider timeProvider)
{
    internal const int Days = 7;

    public async Task<Result<IReadOnlyList<PricedDateFare>, ProviderError>> HandleAsync(FlightSearchCriteria criteria, CancellationToken cancellationToken)
    {
        var provider = providers.ForSearch;
        if (!provider.Capabilities.Implements(ProviderOperation.SearchDateFares))
        {
            return Result<IReadOnlyList<PricedDateFare>, ProviderError>.Success([]);
        }

        var dates = Around(criteria.DepartureDate, DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime));
        // A return already chosen stays: no fare for a departure after it.
        var searchable = dates.Where(date => criteria.ReturnDate is not { } back || date <= back).ToList();
        if (searchable.Count == 0)
        {
            return Result<IReadOnlyList<PricedDateFare>, ProviderError>.Success([.. dates.Select(date => new PricedDateFare(date, null))]);
        }

        var key = DateFaresCache.Key(provider.Id, criteria, searchable);
        var supplierFares = (await cache.FindAsync(key, cancellationToken))?.Fares;
        if (supplierFares is null)
        {
            var result = await provider.SearchDateFaresAsync(criteria, searchable, cancellationToken);
            if (!result.IsSuccess)
            {
                return Result<IReadOnlyList<PricedDateFare>, ProviderError>.Failure(result.Error);
            }

            supplierFares = result.Value;
            await cache.StoreAsync(key, supplierFares, cancellationToken);
        }

        // No price for a flight a search would not offer (F-160).
        var fares = supplierFares.Where(fare => searchable.Contains(fare.DepartureDate) && window.Check(fare.Lowest.Slices) is null).DistinctBy(fare => fare.DepartureDate).ToList();
        var passengers = criteria.Passengers;
        var charges = await FlightPricing.PriceAsync(
            pricing, [.. fares.Select(f => f.Lowest)], passengers.Adults + passengers.Children + passengers.Infants, criteria.Cabin, cancellationToken);
        var prices = fares.Zip(charges).ToDictionary(pair => pair.First.DepartureDate, pair => pair.Second.AddedTo(pair.First.Lowest.TotalPrice));
        return Result<IReadOnlyList<PricedDateFare>, ProviderError>.Success(
            [.. dates.Select(date => new PricedDateFare(date, prices.TryGetValue(date, out var price) ? price : null))]);
    }

    /// <summary>Seven days with the departure in the middle, moved only to stay between today and the sales horizon.</summary>
    internal static IReadOnlyList<DateOnly> Around(DateOnly departure, DateOnly today)
    {
        var last = today.AddDays(SearchFlightsHandler.SalesHorizonDays);
        var start = departure.AddDays(-Days / 2);
        start = start.AddDays(Days - 1) > last ? last.AddDays(1 - Days) : start;
        start = start < today ? today : start;
        return [.. Enumerable.Range(0, Days).Select(start.AddDays)];
    }
}
