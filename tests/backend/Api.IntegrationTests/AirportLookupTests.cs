using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// GET /api/v1/flights/airports (CUS-03): an anonymous lookup over our own airport reference data, validated at the
/// boundary and cacheable by any cache. No supplier is called and no database is needed. The 429 path (F-90) is in
/// <see cref="RateLimitingTests"/>, which controls the client address.
/// </summary>
public sealed class AirportLookupTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string _url = "/api/v1/flights/airports";

    [Theory]
    [InlineData("query=T", "Query")]
    [InlineData("query=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", "Query")] // 51 characters
    [InlineData("query=12", "Query")]
    [InlineData("query=%3Cscript%3E", "Query")]
    [InlineData("query=%20%20T%20%20", "Query")] // 2 characters only with the spaces
    [InlineData("", "Query")]
    [InlineData("query=Tunis&limit=0", "Limit")]
    [InlineData("query=Tunis&limit=11", "Limit")]
    public async Task Invalid_query_is_400_validation_problem(string queryString, string field)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"{_url}?{queryString}", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(TestContext.Current.CancellationToken);
        problem!.Errors.Keys.ShouldContain(key => key.Equals(field, StringComparison.OrdinalIgnoreCase));
        response.Headers.CacheControl?.Public.ShouldNotBe(true);
    }

    [Fact]
    public async Task Lookup_is_anonymous_and_cacheable()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"{_url}?query=Paris", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl.ShouldNotBeNull();
        (response.Headers.CacheControl.Public, response.Headers.CacheControl.MaxAge).ShouldBe((true, TimeSpan.FromHours(1)));
    }

    [Fact]
    public async Task Tunis_returns_TUN()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"{_url}?query=Tunis", TestContext.Current.CancellationToken);

        var airports = (await ReadJson(response))["airports"]!.AsArray();
        var tunis = airports[0]!;
        (tunis["code"]!.GetValue<string>(), tunis["name"]!.GetValue<string>(), tunis["cityName"]!.GetValue<string>(), tunis["countryCode"]!.GetValue<string>(), tunis["timeZone"]!.GetValue<string>())
            .ShouldBe(("TUN", "Tunis-Carthage International Airport", "Tunis", "TN", "Africa/Tunis"));
    }

    [Fact]
    public async Task The_limit_defaults_to_8_and_is_applied()
    {
        using var client = factory.CreateClient();

        using var byDefault = await client.GetAsync($"{_url}?query=International", TestContext.Current.CancellationToken);
        using var limited = await client.GetAsync($"{_url}?query=London&limit=2", TestContext.Current.CancellationToken);

        (await ReadJson(byDefault))["airports"]!.AsArray().Count.ShouldBe(8);
        (await ReadJson(limited))["airports"]!.AsArray().Count.ShouldBe(2);
    }

    [Fact]
    public async Task Unknown_text_is_an_empty_success()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"{_url}?query=Atlantis", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJson(response))["airports"]!.AsArray().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public async Task The_lookup_is_behind_the_same_gate_as_flight_search(string environment)
    {
        using var host = factory.WithWebHostBuilder(b => b.UseEnvironmentWithPayments(environment));
        using var client = host.CreateClient();

        using var response = await client.GetAsync($"{_url}?query=Tunis", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static async Task<JsonNode> ReadJson(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
    }
}
