using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using TravelBooking.Integrations.Flights.Mock;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>ADR 0061, F-164: the add-ons of a selected flight and the server's price for the customer's choices.</summary>
public sealed class FlightAddOnTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _select = "/api/v1/flights/selected-offers";

    [Fact]
    public async Task Choices_are_listed_and_priced_by_the_server_whatever_price_the_client_sends()
    {
        var id = await Select("JFK");
        using var client = api.CreateClient();
        var addOns = await client.GetFromJsonAsync<JsonElement>($"{_select}/{id}/add-ons", TestContext.Current.CancellationToken);
        var flight = addOns.GetProperty("flights")[0];
        var meal = flight.GetProperty("meals")[0];

        using var response = await client.PostAsJsonAsync($"{_select}/{id}/add-on-quotes", new
        {
            seats = new[] { new { traveller = 0, slice = 0, segment = 0, row = 20, column = "A", price = "0.01" } },
            meals = new[] { new { traveller = 1, slice = 0, segment = 0, code = meal.GetProperty("code").GetString(), quantity = 2 } },
            bags = new[] { new { traveller = 0, slice = 0, code = "XB10" } },
            insurance = true,
            total = "0.01",
        }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var quote = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        (Amount(quote, "seats"), Amount(quote, "meals"), Amount(quote, "bags"), Amount(quote, "insurance"), Amount(quote, "total"))
            .ShouldBe((12m, 48m, 45m, 39m, 144m));
    }

    [Fact]
    public async Task A_choice_that_is_not_offered_is_refused_and_a_malformed_one_is_invalid()
    {
        var id = await Select("JFK");

        await Refused(id, new { seats = new[] { new { traveller = 0, slice = 0, segment = 0, row = 99, column = "A" } } }, 422, "add-on-not-available");

        using var client = api.CreateClient();
        using var tooMany = await client.PostAsJsonAsync(
            $"{_select}/{id}/add-on-quotes",
            new { bags = Enumerable.Repeat(new { traveller = 0, slice = 0, code = "XB10" }, 301) },
            TestContext.Current.CancellationToken);
        tooMany.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var nulls = await client.PostAsJsonAsync(
            $"{_select}/{id}/add-on-quotes", new { seats = (object?)null, meals = new object?[] { null } }, TestContext.Current.CancellationToken);
        nulls.IsSuccessStatusCode.ShouldBeTrue(await nulls.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_unknown_selection_and_a_sold_out_flight_offer_nothing()
    {
        await Refused(Guid.NewGuid(), new { }, 404, "selected-offer-not-found");
        await Refused(await Select(MockRevalidationScenarios.SoldOutDestination), new { }, 422, "sold-out");
    }

    [Fact]
    public async Task Another_customers_selection_is_not_found()
    {
        var id = await Select("JFK", TestCustomerTokens.For("add-ons-owner", DateTimeOffset.UtcNow));
        using var other = Client(TestCustomerTokens.For("add-ons-other", DateTimeOffset.UtcNow));
        using var owner = Client(TestCustomerTokens.For("add-ons-owner", DateTimeOffset.UtcNow));

        using var refused = await other.GetAsync($"{_select}/{id}/add-ons", TestContext.Current.CancellationToken);
        using var refusedQuote = await other.PostAsJsonAsync($"{_select}/{id}/add-on-quotes", new { }, TestContext.Current.CancellationToken);
        using var allowed = await owner.GetAsync($"{_select}/{id}/add-ons", TestContext.Current.CancellationToken);

        (refused.StatusCode, refusedQuote.StatusCode, allowed.StatusCode).ShouldBe((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.OK));
    }

    private async Task Refused(Guid id, object choices, int status, string type)
    {
        using var client = api.CreateClient();
        using var response = await client.PostAsJsonAsync($"{_select}/{id}/add-on-quotes", choices, TestContext.Current.CancellationToken);
        ((int)response.StatusCode).ShouldBe(status);
        (await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken))!.Type.ShouldBe(type);
    }

    private async Task<Guid> Select(string destination, string? token = null)
    {
        using var client = Client(token);
        var departureDate = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(30).ToString("yyyy-MM-dd");
        using var search = await client.PostAsJsonAsync("/api/v1/flights/searches", new { origin = "LHR", destination, departureDate, adults = 2 }, TestContext.Current.CancellationToken);
        var found = await search.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        using var selected = await client.PostAsJsonAsync(
            _select,
            new { searchId = found.GetProperty("searchId").GetGuid(), offerId = found.GetProperty("offers")[0].GetProperty("offerId").GetGuid() },
            TestContext.Current.CancellationToken);
        selected.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await selected.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("selectedOfferId").GetGuid();
    }

    private HttpClient Client(string? token)
    {
        var client = api.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        }

        return client;
    }

    private static decimal Amount(JsonElement quote, string section) =>
        decimal.Parse(quote.GetProperty(section).GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
}
