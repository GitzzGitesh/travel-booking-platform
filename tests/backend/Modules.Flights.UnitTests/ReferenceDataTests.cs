using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Infrastructure.ReferenceData;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.UnitTests;

/// <summary>
/// The airport lookup behind GET /api/v1/flights/airports (CUS-03): our own reference data, ranked by code, city and
/// name, accent-insensitive. It never fails: unknown text is an empty list.
/// </summary>
public sealed class AirportLookupTests
{
    private static readonly IAirportDirectory _airports = new EmbeddedAirportDirectory();

    [Theory]
    [InlineData("  ")]
    [InlineData("--")]
    [InlineData("'.")]
    [InlineData("")]
    public void Whitespace_and_punctuation_only_queries_match_nothing(string query) =>
        _airports.Search(query, 10).ShouldBeEmpty();

    [Fact]
    public void Unknown_text_returns_empty() =>
        _airports.Search("Atlantis", 10).ShouldBeEmpty();

    [Theory]
    [InlineData("TUN")]
    [InlineData("tun")]
    [InlineData(" Tun ")]
    public void Exact_code_ranks_first(string query) =>
        Codes(query, 10)[0].ShouldBe("TUN");

    [Fact]
    public void Tunis_finds_TUN() =>
        Codes("Tunis", 10)[0].ShouldBe("TUN");

    [Fact]
    public void Carthage_finds_TUN_by_name_token() =>
        Codes("carthage", 10).ShouldContain("TUN");

    [Theory]
    [InlineData("sao")]
    [InlineData("São")]
    [InlineData("SAO PAULO")]
    public void Diacritics_are_folded_Sao_finds_GRU(string query) =>
        Codes(query, 10).ShouldContain("GRU");

    [Fact]
    public void A_multi_airport_city_returns_its_airports_adjacent()
    {
        var london = Codes("London", 10);

        london.Take(4).OrderBy(c => c, StringComparer.Ordinal).ShouldBe(["LGW", "LHR", "LTN", "STN"]);
    }

    [Fact]
    public void A_city_prefix_ranks_before_a_token_and_a_name_match()
    {
        // "Par" starts the city Paris (tier 1); no other airport's city starts with it before them.
        Codes("Par", 10).Take(2).OrderBy(c => c, StringComparer.Ordinal).ShouldBe(["CDG", "ORY"]);
    }

    [Fact]
    public void Every_query_token_must_prefix_a_city_or_name_token()
    {
        Codes("new york", 10).OrderBy(c => c, StringComparer.Ordinal).ShouldBe(["EWR", "JFK", "LGA"]);
        Codes("heathrow london", 10).ShouldBe(["LHR"]);
        Codes("heathrow paris", 10).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Limit_is_applied(int limit) =>
        _airports.Search("a", limit).Count.ShouldBeLessThanOrEqualTo(limit);

    [Fact]
    public void Limit_is_applied_to_a_query_with_many_matches() =>
        _airports.Search("International", 5).Count.ShouldBe(5);

    [Fact]
    public void Embedded_dataset_contains_every_Tunisian_commercial_airport_and_the_suggested_route_airports()
    {
        string[] tunisia = ["TUN", "DJE", "MIR", "NBE", "SFA", "TOE", "GAF", "GAE", "TBJ"];
        string[] routes = ["CDG", "ORY", "LYS", "NCE", "MRS", "FCO", "IST", "DXB", "JED", "ALG", "CMN", "BRU", "FRA", "GVA", "LHR"];

        foreach (var code in tunisia.Concat(routes))
        {
            _airports.Find(new AirportCode(code)).ShouldNotBeNull(code);
        }

        tunisia.ShouldAllBe(code => _airports.Find(new AirportCode(code))!.CountryCode == "TN");
    }

    private static List<string> Codes(string query, int limit) => [.. _airports.Search(query, limit).Select(a => a.Code.Value)];
}

/// <summary>Airline names (CUS-04): our own reference data; a carrier outside it is shown by its code.</summary>
public sealed class AirlineDirectoryTests
{
    [Fact]
    public void Duplicate_code_fails_at_startup()
    {
        var tunisair = new Airline("TU", "Tunisair");

        Should.Throw<InvalidOperationException>(() => new EmbeddedAirlineDirectory([tunisair, new Airline("TU", "Tunisair Express")]));
    }

    [Theory]
    [InlineData("T")]
    [InlineData("TUN")]
    [InlineData("tu")]
    [InlineData("12")]
    [InlineData("T-")]
    public void Invalid_code_fails_at_startup(string code) =>
        Should.Throw<ArgumentException>(() => new Airline(code, "Some airline"));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_blank_name_fails_at_startup(string name) =>
        Should.Throw<ArgumentException>(() => new Airline("TU", name));

    [Fact]
    public void Embedded_dataset_loads_and_contains_TU_BJ_UG()
    {
        var airlines = new EmbeddedAirlineDirectory();

        airlines.Count.ShouldBeGreaterThanOrEqualTo(40);
        airlines.Find("TU")!.Name.ShouldBe("Tunisair");
        airlines.Find("BJ")!.Name.ShouldBe("Nouvelair");
        airlines.Find("UG")!.Name.ShouldBe("Tunisair Express");
        new Airline("W6", "Wizz Air").Code.ShouldBe("W6");
    }

    [Fact]
    public void An_unknown_carrier_is_not_found_rather_than_an_error()
    {
        var airlines = new EmbeddedAirlineDirectory();

        airlines.Find("ZZ").ShouldBeNull();
        airlines.Find("not a code").ShouldBeNull();
    }
}
