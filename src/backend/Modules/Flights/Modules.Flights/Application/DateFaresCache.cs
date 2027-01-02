using System.Globalization;
using Microsoft.Extensions.Caching.Hybrid;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Application;

/// <summary>A supplier's fares for a fare strip, as it gave them: before our charges and the booking window.</summary>
internal sealed record CachedDateFares(IReadOnlyList<FlightDateFare> Fares);

/// <summary>
/// The fare strip's supplier answers in <see cref="HybridCache"/> for a few minutes, shared by every customer who asks the
/// same question: the strip is an indication, and choosing a date runs a full search. Keys hold the route, the dates, the
/// passenger counts and the cabin only, never personal data. Failures are never stored.
/// </summary>
internal sealed class DateFaresCache(HybridCache cache)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private static readonly HybridCacheEntryOptions _store = new() { Expiration = Lifetime, LocalCacheExpiration = Lifetime };

    private static readonly HybridCacheEntryOptions _readOnly = new()
    {
        Flags = HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite,
    };

    public async Task<CachedDateFares?> FindAsync(string key, CancellationToken cancellationToken) =>
        await cache.GetOrCreateAsync<CachedDateFares?>(key, static _ => ValueTask.FromResult<CachedDateFares?>(null), _readOnly, cancellationToken: cancellationToken);

    public async Task StoreAsync(string key, IReadOnlyList<FlightDateFare> fares, CancellationToken cancellationToken) =>
        await cache.SetAsync(key, new CachedDateFares(fares), _store, cancellationToken: cancellationToken);

    /// <summary>Everything the supplier is asked, so two different questions never share an answer.</summary>
    public static string Key(string providerId, FlightSearchCriteria criteria, IReadOnlyList<DateOnly> dates)
    {
        var passengers = criteria.Passengers;
        return string.Create(CultureInfo.InvariantCulture,
            $"flights:date-fares:{providerId}:{criteria.Origin.Value}-{criteria.Destination.Value}:{criteria.DepartureDate:yyyyMMdd}:{criteria.ReturnDate:yyyyMMdd}:{dates[0]:yyyyMMdd}-{dates[^1]:yyyyMMdd}:{passengers.Adults}-{passengers.Children}-{passengers.Infants}:{criteria.Cabin}");
    }
}
