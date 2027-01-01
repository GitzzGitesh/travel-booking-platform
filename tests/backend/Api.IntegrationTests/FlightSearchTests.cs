using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// POST /api/v1/flights/searches end to end: HTTP → Flights module → IFlightProvider → deterministic mock (ADR 0004).
/// Provider scenarios are selected through the mock's configuration, as a deployment would.
/// </summary>
public sealed class FlightSearchTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string _url = "/api/v1/flights/searches";

    // No database here: pricing finds no rules, so offers carry zero charges (ADR 0038). Pricing itself is tested with SQL.
    private readonly WebApplicationFactory<Program> _api = factory.WithNoPricingRules();

    private static readonly string _inThirtyDays = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30).ToString("yyyy-MM-dd");
    private static readonly string _inThirtySevenDays = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(37).ToString("yyyy-MM-dd");

    [Fact]
    public async Task One_way_search_returns_priced_offers_with_local_times()
    {
        using var client = _api.CreateClient();

        using var response = await client.PostAsJsonAsync(_url, new { origin = "LHR", destination = "JFK", departureDate = _inThirtyDays }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var offers = (await ReadJson(response))["offers"]!.AsArray();
        offers.Count.ShouldBe(3);
        foreach (var offer in offers)
        {
            // Money amounts are JSON strings; no supplier offer token is exposed.
            offer!["totalPrice"]!["amount"]!.GetValueKind().ShouldBe(System.Text.Json.JsonValueKind.String);
            offer["totalPrice"]!["currency"]!.GetValue<string>().ShouldBe("TND");
            offer.AsObject().ContainsKey("reference").ShouldBeFalse();
            var segment = offer["slices"]!.AsArray().ShouldHaveSingleItem()!["segments"]!.AsArray()[0]!;
            segment["origin"]!.GetValue<string>().ShouldBe("LHR");
            segment["destination"]!.GetValue<string>().ShouldBe("JFK");
            segment["departureLocal"]!.GetValue<string>().ShouldStartWith(_inThirtyDays);
            segment["departureLocal"]!.GetValue<string>().ShouldNotContain("Z");
        }
    }

    [Fact]
    public async Task Offers_carry_fare_facts_airports_and_time_zones()
    {
        using var client = _api.CreateClient();

        using var response = await client.PostAsJsonAsync(_url, new { origin = "LHR", destination = "JFK", departureDate = _inThirtyDays }, TestContext.Current.CancellationToken);

        var body = await ReadJson(response);
        var offer = body["offers"]!.AsArray()[1]!;
        var fare = offer["fare"]!;
        var adult = fare["priceBreakdown"]!["passengers"]!.AsArray().ShouldHaveSingleItem()!;
        (adult["type"]!.GetValue<string>(), adult["count"]!.GetValue<int>()).ShouldBe(("Adult", 1));
        var total = decimal.Parse(offer["totalPrice"]!["amount"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
        (Amount(fare["priceBreakdown"]!["baseFare"]!) + Amount(fare["priceBreakdown"]!["taxesAndFees"]!)).ShouldBe(total);
        (fare["validatingCarrier"]!.GetValue<string>(), fare["refund"]!.GetValue<string>(), fare["change"]!.GetValue<string>()).ShouldBe(("ZZ", "NotAllowed", "AllowedWithFee"));
        fare["baggage"]!["checkedBags"]!.GetValue<int>().ShouldBe(0);
        fare["ticketingDeadline"].ShouldNotBeNull();

        // A codeshare leg, its stated flying time, and the IANA zone of each local time.
        var segment = offer["slices"]!.AsArray()[0]!["segments"]!.AsArray()[0]!;
        (segment["marketingCarrier"]!.GetValue<string>(), segment["operatingCarrier"]!.GetValue<string>()).ShouldBe(("ZZ", "ZY"));
        segment["durationMinutes"]!.GetValue<int>().ShouldBe(135);
        (segment["originTimeZone"]!.GetValue<string>(), segment["destinationTimeZone"]!.GetValue<string>()).ShouldBe(("Europe/London", "America/New_York"));

        var airports = body["airports"]!.AsArray().Select(a => (a!["code"]!.GetValue<string>(), a["timeZone"]!.GetValue<string>())).ToList();
        airports.ShouldBe([("JFK", "America/New_York"), ("LHR", "Europe/London")]);
    }

    // ADR 0056: one offer a flight, with its fare families to compare; each option is an offer of its own to select.
    [Fact]
    public async Task An_offer_lists_its_flights_fare_families_lowest_first_with_what_each_includes_and_costs_to_change()
    {
        using var client = _api.CreateClient();

        using var response = await client.PostAsJsonAsync(_url, new { origin = "LHR", destination = "JFK", departureDate = _inThirtyDays }, TestContext.Current.CancellationToken);

        foreach (var offer in (await ReadJson(response))["offers"]!.AsArray())
        {
            var options = offer!["fareOptions"]!.AsArray();
            options.Select(o => o!["fare"]!["family"]!.GetValue<string>()).ShouldBe(["Saver", "Flexi", "Refundable Plus"]);
            options[0]!["offerId"]!.GetValue<Guid>().ShouldBe(offer["offerId"]!.GetValue<Guid>());
            options.Select(o => o!["offerId"]!.GetValue<Guid>()).Distinct().Count().ShouldBe(3);
            var prices = options.Select(o => Amount(o!["totalPrice"]!)).ToList();
            prices.ShouldBe(prices.Order());

            var flexi = options[1]!["fare"]!["penalties"]!.AsArray().First(p => p!["kind"]!.GetValue<string>() == "Cancellation")!;
            (flexi["allowance"]!.GetValue<string>(), flexi["untilHoursBeforeDeparture"]!.GetValue<int>()).ShouldBe(("AllowedWithFee", 24));
            Amount(flexi["fee"]!).ShouldBeGreaterThan(0);
            flexi["untilLocal"]!.GetValue<string>().ShouldStartWith(DateOnly.Parse(_inThirtyDays, System.Globalization.CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd"));
        }
    }

    [Fact]
    public async Task The_date_strip_has_seven_days_around_the_departure_and_the_price_a_search_finds()
    {
        using var client = _api.CreateClient();
        var search = new { origin = "LHR", destination = "JFK", departureDate = _inThirtyDays };

        using var strip = await client.PostAsJsonAsync("/api/v1/flights/date-fares", search, TestContext.Current.CancellationToken);
        using var found = await client.PostAsJsonAsync(_url, search, TestContext.Current.CancellationToken);
        using var invalid = await client.PostAsJsonAsync("/api/v1/flights/date-fares", new { origin = "LHR", destination = "LHR", departureDate = _inThirtyDays }, TestContext.Current.CancellationToken);

        var dates = (await ReadJson(strip))["dates"]!.AsArray();
        dates.Count.ShouldBe(7);
        dates[3]!["departureDate"]!.GetValue<string>().ShouldBe(_inThirtyDays);
        Amount(dates[3]!["fromPrice"]!).ShouldBe((await ReadJson(found))["offers"]!.AsArray().Min(o => Amount(o!["totalPrice"]!)));
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_airport_outside_the_reference_data_is_shown_by_code_only()
    {
        using var client = _api.CreateClient();

        using var response = await client.PostAsJsonAsync(_url, new { origin = "LHR", destination = "ZPC", departureDate = _inThirtyDays }, TestContext.Current.CancellationToken);

        var body = await ReadJson(response);
        body["airports"]!.AsArray().Select(a => a!["code"]!.GetValue<string>()).ShouldBe(["LHR"]);
        var segment = body["offers"]!.AsArray()[0]!["slices"]!.AsArray()[0]!["segments"]!.AsArray()[0]!;
        segment["durationMinutes"]!.GetValue<int>().ShouldBe(135); // stated by the supplier
        segment["destinationTimeZone"].ShouldBeNull();
    }

    [Fact]
    public async Task Search_returns_airline_names_for_known_carriers_only()
    {
        // The mock's carriers (ZZ marketing and validating, ZY operating) are synthetic: not in the real dataset.
        using var client = _api.CreateClient();
        using var withNames = _api.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.AddSingleton<TravelBooking.Modules.Flights.Application.IAirlineDirectory>(new OneAirline("ZZ", "Zulu Air"))));
        using var namedClient = withNames.CreateClient();
        var search = new { origin = "LHR", destination = "JFK", departureDate = _inThirtyDays };

        using var unnamed = await client.PostAsJsonAsync(_url, search, TestContext.Current.CancellationToken);
        using var named = await namedClient.PostAsJsonAsync(_url, search, TestContext.Current.CancellationToken);

        (await ReadJson(unnamed))["airlines"]!.AsArray().ShouldBeEmpty();
        var airlines = (await ReadJson(named))["airlines"]!.AsArray();
        var zulu = airlines.ShouldHaveSingleItem()!;
        (zulu["code"]!.GetValue<string>(), zulu["name"]!.GetValue<string>()).ShouldBe(("ZZ", "Zulu Air"));
    }

    [Fact]
    public async Task Slice_duration_is_returned()
    {
        using var client = _api.CreateClient();

        using var known = await client.PostAsJsonAsync(_url, new { origin = "LHR", destination = "JFK", departureDate = _inThirtyDays }, TestContext.Current.CancellationToken);
        using var unknownZone = await client.PostAsJsonAsync(_url, new { origin = "ZPA", destination = "ZPC", departureDate = _inThirtyDays }, TestContext.Current.CancellationToken);

        foreach (var offer in (await ReadJson(known))["offers"]!.AsArray())
        {
            var slice = offer!["slices"]!.AsArray().ShouldHaveSingleItem()!;
            // A nonstop's journey time is its flying time, as stated by the supplier.
            slice["durationMinutes"]!.GetValue<int>().ShouldBe(slice["segments"]!.AsArray()[0]!["durationMinutes"]!.GetValue<int>());
        }

        // Stated by the supplier, so known even where the zones are not.
        (await ReadJson(unknownZone))["offers"]!.AsArray()[0]!["slices"]!.AsArray()[0]!["durationMinutes"]!.GetValue<int>().ShouldBe(135);
    }

    private sealed class OneAirline(string code, string name) : TravelBooking.Modules.Flights.Application.IAirlineDirectory
    {
        public TravelBooking.Modules.Flights.Application.Airline? Find(string carrierCode) => carrierCode == code ? new(code, name) : null;
    }

    private static decimal Amount(System.Text.Json.Nodes.JsonNode money) =>
        decimal.Parse(money["amount"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Round_trip_search_in_business_returns_outbound_and_return_slices()
    {
        using var client = _api.CreateClient();
        var search = new { origin = "LHR", destination = "JFK", departureDate = _inThirtyDays, returnDate = _inThirtySevenDays, adults = 2, children = 1, infants = 1, cabin = "Business" };

        using var response = await client.PostAsJsonAsync(_url, search, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var slices = (await ReadJson(response))["offers"]!.AsArray()[0]!["slices"]!.AsArray();
        slices.Count.ShouldBe(2);
        slices[1]!["segments"]!.AsArray()[0]!["origin"]!.GetValue<string>().ShouldBe("JFK");
    }

    [Theory]
    [InlineData("""{ "origin": "lhr", "destination": "JFK", "departureDate": "2099-01-01" }""", "Origin")]
    [InlineData("""{ "destination": "JFK", "departureDate": "2099-01-01" }""", "Origin")]
    [InlineData("""{ "origin": "LHR", "destination": "LHR", "departureDate": "2099-01-01" }""", "Destination")]
    [InlineData("""{ "origin": "LHR", "destination": "JFK" }""", "DepartureDate")]
    [InlineData("""{ "origin": "LHR", "destination": "JFK", "departureDate": "2099-01-10", "returnDate": "2099-01-09" }""", "ReturnDate")]
    [InlineData("""{ "origin": "LHR", "destination": "JFK", "departureDate": "2099-01-01", "adults": 0 }""", "Adults")]
    [InlineData("""{ "origin": "LHR", "destination": "JFK", "departureDate": "2099-01-01", "adults": 1, "infants": 2 }""", "Infants")]
    [InlineData("""{ "origin": "LHR", "destination": "JFK", "departureDate": "2099-01-01", "adults": 8, "children": 2 }""", "Children")]
    [InlineData("""{ "origin": "LHR", "destination": "JFK", "departureDate": "2020-01-01" }""", "DepartureDate")]
    [InlineData("""{ "origin": "LHR", "destination": "JFK", "departureDate": "9999-12-31" }""", "DepartureDate")]
    public async Task Invalid_searches_are_rejected_with_a_validation_problem(string json, string field)
    {
        using var client = _api.CreateClient();
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(_url, content, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(TestContext.Current.CancellationToken);
        problem!.Errors.Keys.ShouldContain(field);
    }

    // Only documented enum names are accepted: no unknown names, no integers (defined or not), no numeric strings.
    [Theory]
    [InlineData("\"Sleeper\"")]
    [InlineData("2")]
    [InlineData("99")]
    [InlineData("\"2\"")]
    public async Task Cabins_outside_the_documented_names_are_rejected(string cabinJson)
    {
        using var client = _api.CreateClient();
        using var content = new StringContent($$"""{ "origin": "LHR", "destination": "JFK", "departureDate": "{{_inThirtyDays}}", "cabin": {{cabinJson}} }""", System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(_url, content, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task No_availability_is_an_empty_success()
    {
        using var client = WithScenario("NoResults").CreateClient();

        using var response = await client.PostAsJsonAsync(_url, new { origin = "LHR", destination = "JFK", departureDate = _inThirtyDays }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJson(response))["offers"]!.AsArray().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Unavailable")]
    [InlineData("RateLimited")]
    public async Task Provider_outages_are_503_problems_without_supplier_details(string scenario)
    {
        using var client = WithScenario(scenario).CreateClient();

        using var response = await client.PostAsJsonAsync(_url, new { origin = "LHR", destination = "JFK", departureDate = _inThirtyDays }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken);
        problem!.Type.ShouldBe("provider-unavailable");
        problem.Extensions.ShouldContainKey("traceId");
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldNotContain("scenario", Case.Insensitive);
    }

    [Fact]
    public async Task F06_search_fails_closed_with_a_try_again_problem_when_the_pricing_rules_cannot_be_read()
    {
        // No Pricing database is configured: never offers priced without our charges (fail closed).
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(_url, new { origin = "LHR", destination = "JFK", departureDate = _inThirtyDays }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken);
        problem!.Type.ShouldBe("try-again");
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldNotContain("Pricing", Case.Insensitive);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public async Task Flight_search_is_not_exposed_outside_development(string environment)
    {
        using var host = _api.WithWebHostBuilder(b => b.UseEnvironmentWithPayments(environment));
        using var client = host.CreateClient();

        using var response = await client.PostAsJsonAsync(_url, new { origin = "LHR", destination = "JFK", departureDate = _inThirtyDays }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private WebApplicationFactory<Program> WithScenario(string scenario) =>
        _api.WithWebHostBuilder(b => b.UseSetting("Integrations:Flights:Mock:Scenario", scenario));

    private static async Task<JsonNode> ReadJson(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
}
