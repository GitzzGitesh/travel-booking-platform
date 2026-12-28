using System.Collections.Frozen;
using System.Text.Json;
using TravelBooking.Modules.Flights.Application;

namespace TravelBooking.Modules.Flights.Infrastructure.ReferenceData;

/// <summary>
/// The airline dataset embedded in this assembly (<c>airlines.json</c>), loaded and validated once like the airports:
/// every code is an IATA designator, every name non-blank, and no code appears twice. A bad dataset fails at startup.
/// </summary>
internal sealed class EmbeddedAirlineDirectory : IAirlineDirectory
{
    private const string _resourceName = "TravelBooking.Modules.Flights.Infrastructure.ReferenceData.airlines.json";

    private readonly FrozenDictionary<string, Airline> _airlines;

    public EmbeddedAirlineDirectory()
        : this(Load())
    {
    }

    internal EmbeddedAirlineDirectory(IEnumerable<Airline> airlines)
    {
        var list = airlines.ToList();
        if (list.GroupBy(a => a.Code).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
        {
            throw new InvalidOperationException($"Airline {duplicate.Key} appears more than once in the dataset.");
        }

        _airlines = list.ToFrozenDictionary(a => a.Code, StringComparer.Ordinal);
    }

    public int Count => _airlines.Count;

    public Airline? Find(string code) => _airlines.GetValueOrDefault(code);

    private static IEnumerable<Airline> Load()
    {
        using var stream = typeof(EmbeddedAirlineDirectory).Assembly.GetManifestResourceStream(_resourceName)
            ?? throw new InvalidOperationException($"The airline dataset {_resourceName} is not embedded.");
        var dataset = JsonSerializer.Deserialize<Dataset>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("The airline dataset is empty.");
        if (dataset.Version != 1)
        {
            throw new InvalidOperationException($"Unsupported airline dataset version {dataset.Version}.");
        }

        return dataset.Airlines.Select(a => new Airline(a.Code, a.Name));
    }

    private sealed record Dataset(int Version, List<Entry> Airlines);

    private sealed record Entry(string Code, string Name);
}
