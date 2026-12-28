using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Infrastructure.ReferenceData;

/// <summary>
/// The airport dataset embedded in this assembly (<c>airports.json</c>), loaded and validated once: every code is a valid
/// IATA code, every zone a known IANA zone, and no code appears twice. A bad dataset fails at startup, never mid-request.
/// The search index (folded city and name tokens) is built once with it, so a lookup is an in-memory scan of a small set.
/// </summary>
internal sealed class EmbeddedAirportDirectory : IAirportDirectory
{
    private const string _resourceName = "TravelBooking.Modules.Flights.Infrastructure.ReferenceData.airports.json";

    private readonly FrozenDictionary<AirportCode, Airport> _airports;
    private readonly IndexEntry[] _index;

    public EmbeddedAirportDirectory()
        : this(Load())
    {
    }

    internal EmbeddedAirportDirectory(IEnumerable<Airport> airports)
    {
        var list = airports.ToList();
        if (list.GroupBy(a => a.Code).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
        {
            throw new InvalidOperationException($"Airport {duplicate.Key} appears more than once in the dataset.");
        }

        _airports = list.ToFrozenDictionary(a => a.Code);
        _index = [.. list.Select(a => new IndexEntry(a, string.Join(' ', Tokens(a.CityName)), Tokens(a.CityName), Tokens(a.Name)))];
    }

    public int Count => _airports.Count;

    public Airport? Find(AirportCode code) => _airports.GetValueOrDefault(code);

    /// <summary>
    /// Ranks by tier: 0 the code is the query; 1 the city starts with the whole query; 2 a city word starts with it;
    /// 3 every query word starts a city or name word. Then by city and code, so one city's airports stay together.
    /// </summary>
    public IReadOnlyList<Airport> Search(string query, int limit)
    {
        var words = Tokens(query);
        if (words.Length == 0 || limit < 1)
        {
            return [];
        }

        var phrase = string.Join(' ', words);
        return [.. _index
            .Select(entry => (entry, tier: Tier(entry, phrase, words)))
            .Where(match => match.tier >= 0)
            .OrderBy(match => match.tier)
            .ThenBy(match => match.entry.City, StringComparer.Ordinal)
            .ThenBy(match => match.entry.Airport.Code.Value, StringComparer.Ordinal)
            .Take(limit)
            .Select(match => match.entry.Airport)];
    }

    private static int Tier(IndexEntry entry, string phrase, string[] words)
    {
        if (words.Length == 1 && entry.Airport.Code.Value == phrase)
        {
            return 0;
        }

        if (entry.City.StartsWith(phrase, StringComparison.Ordinal))
        {
            return 1;
        }

        if (words.Length == 1 && entry.CityWords.Any(w => w.StartsWith(phrase, StringComparison.Ordinal)))
        {
            return 2;
        }

        return words.All(q => entry.CityWords.Any(w => w.StartsWith(q, StringComparison.Ordinal)) || entry.NameWords.Any(w => w.StartsWith(q, StringComparison.Ordinal)))
            ? 3
            : -1;
    }

    /// <summary>Upper-case words without accents, split on anything that is not a letter: "Tunis-Carthage" is TUNIS, CARTHAGE.</summary>
    internal static string[] Tokens(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            folded.Append(char.IsLetter(c) ? char.ToUpperInvariant(c) : ' ');
        }

        return folded.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static IEnumerable<Airport> Load()
    {
        using var stream = typeof(EmbeddedAirportDirectory).Assembly.GetManifestResourceStream(_resourceName)
            ?? throw new InvalidOperationException($"The airport dataset {_resourceName} is not embedded.");
        var dataset = JsonSerializer.Deserialize<Dataset>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("The airport dataset is empty.");
        if (dataset.Version != 1)
        {
            throw new InvalidOperationException($"Unsupported airport dataset version {dataset.Version}.");
        }

        return dataset.Airports.Select(a => new Airport(new AirportCode(a.Code), a.Name, a.City, a.Country, a.TimeZone));
    }

    /// <param name="City">The city's words, joined by one space.</param>
    private sealed record IndexEntry(Airport Airport, string City, string[] CityWords, string[] NameWords);

    private sealed record Dataset(int Version, List<Entry> Airports);

    private sealed record Entry(string Code, string Name, string City, string Country, string TimeZone);
}
