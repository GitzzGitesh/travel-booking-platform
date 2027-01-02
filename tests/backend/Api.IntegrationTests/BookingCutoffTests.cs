using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.Integrations.Payments.Mock;
using TravelBooking.Modules.Payments.Infrastructure;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// F-160 and F-161 over HTTP, each step with the problem the customer is shown: one day at Accra airport (on UTC all
/// year), where the mock's flights leave at 07:05, 12:40 and 18:25. Its own clock, which only moves forward.
/// </summary>
public sealed class BookingCutoffTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    [Fact]
    public async Task Flights_stop_being_sold_four_hours_before_they_leave_at_every_step()
    {
        var token = TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow);
        var day = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1), TimeSpan.Zero);

        // 08:30: the 07:05 has left; the 12:40 is 4 hours and 10 minutes away.
        api.Clock.SetUtcNow(day.AddHours(8.5));
        var morning = await Search(day);
        Departures(morning).ShouldBe(["12:40", "18:25"]);
        var paid = await ReadyOrder(token, morning, offer: 0);
        var confirmed = await Confirmed(token, morning, offer: 0, fare: 1);
        var selected = await Selected(token, morning, offer: 0, fare: 2);

        // 08:41: 3 hours and 59 minutes. Nothing that was still possible at 08:30 goes on.
        api.Clock.SetUtcNow(day.AddHours(8).AddMinutes(41));
        Departures(await Search(day)).ShouldBe(["18:25"]);
        var late = morning.GetProperty("offers")[0].GetProperty("fareOptions")[0].GetProperty("offerId").GetGuid();
        using var select = await Send(HttpMethod.Post, "/api/v1/flights/selected-offers", TestCustomerTokens.For("object-other", DateTimeOffset.UtcNow),
            new { searchId = morning.GetProperty("searchId").GetGuid(), offerId = late });
        using var check = await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selected}/revalidations", token);
        using var order = await Send(HttpMethod.Post, "/api/v1/orders", token, new { selectedOfferId = confirmed }, $"order-{Guid.NewGuid():N}");
        using var checkout = await Send(HttpMethod.Post, $"/api/v1/orders/{paid}/checkout", token, new { paymentMethodToken = MockPaymentMethods.Approved }, $"pay-{Guid.NewGuid():N}");
        foreach (var refused in new[] { select, check, order, checkout })
        {
            await ShouldBe(refused, "departure-too-soon");
        }

        using (var scope = api.Services.CreateScope())
        {
            (await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().PaymentAttempts.CountAsync(a => a.OrderId == paid, Ct)).ShouldBe(0); // never charged or held
        }

        // 15:00: every flight of the day has left, or leaves too soon. A return the same day changes nothing about that.
        api.Clock.SetUtcNow(day.AddHours(15));
        using var today = await PostSearch(day, back: null);
        await ShouldBe(today, "departure-too-soon", "up to 4 hours before departure");

        // The price strip has no price for a day a search would refuse.
        using var strip = await Send(HttpMethod.Post, "/api/v1/flights/date-fares", token, Criteria(day, null));
        var prices = (await Read(strip)).GetProperty("dates").EnumerateArray()
            .ToDictionary(d => d.GetProperty("departureDate").GetString()!, d => d.GetProperty("fromPrice").ValueKind);
        prices[Day(day)].ShouldBe(JsonValueKind.Null);
        prices[Day(day.AddDays(1))].ShouldBe(JsonValueKind.Object);
    }

    [Fact]
    public async Task F161_a_same_day_return_is_offered_only_when_it_leaves_after_the_outbound_has_landed()
    {
        var day = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(30), TimeSpan.Zero);

        using var response = await PostSearch(day, back: day);

        // The 18:25, which the mock pairs with a return at 18:25 the same evening, is not there.
        var offers = (await Read(response)).GetProperty("offers").EnumerateArray()
            .Select(o => string.Join(" ", o.GetProperty("slices").EnumerateArray().Select(s => Time(s.GetProperty("segments")[0]))));
        offers.ShouldBe(["07:05 12:40", "12:40 18:25"], ignoreOrder: true);
    }

    private static IEnumerable<string> Departures(JsonElement search) =>
        search.GetProperty("offers").EnumerateArray().Select(o => Time(o.GetProperty("slices")[0].GetProperty("segments")[0])).Order();

    private static string Time(JsonElement segment) => segment.GetProperty("departureLocal").GetString()![11..16];

    private static string Day(DateTimeOffset day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static object Criteria(DateTimeOffset day, DateTimeOffset? back) =>
        new { origin = "ACC", destination = "ABJ", departureDate = Day(day), returnDate = back is { } date ? Day(date) : null };

    private async Task<HttpResponseMessage> PostSearch(DateTimeOffset day, DateTimeOffset? back)
    {
        using var client = api.CreateClient();
        return await client.PostAsJsonAsync("/api/v1/flights/searches", Criteria(day, back), Ct);
    }

    private async Task<JsonElement> Search(DateTimeOffset day)
    {
        using var response = await PostSearch(day, back: null);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await Read(response);
    }

    private async Task<Guid> Selected(string token, JsonElement search, int offer, int fare)
    {
        var found = search.GetProperty("offers").EnumerateArray().OrderBy(o => Time(o.GetProperty("slices")[0].GetProperty("segments")[0])).ElementAt(offer);
        using var response = await Send(HttpMethod.Post, "/api/v1/flights/selected-offers", token,
            new { searchId = search.GetProperty("searchId").GetGuid(), offerId = found.GetProperty("fareOptions")[fare].GetProperty("offerId").GetGuid() });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await Read(response)).GetProperty("selectedOfferId").GetGuid();
    }

    private async Task<Guid> Confirmed(string token, JsonElement search, int offer, int fare)
    {
        var selected = await Selected(token, search, offer, fare);
        using var response = await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selected}/revalidations", token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return selected;
    }

    private async Task<Guid> ReadyOrder(string token, JsonElement search, int offer)
    {
        var selected = await Confirmed(token, search, offer, fare: 0);
        using var created = await Send(HttpMethod.Post, "/api/v1/orders", token, new { selectedOfferId = selected }, $"order-{Guid.NewGuid():N}");
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var order = (await Read(created)).GetProperty("orderId").GetGuid();
        using var travellers = await Send(HttpMethod.Put, $"/api/v1/orders/{order}/travellers", token, new
        {
            contact = new { email = "ada@example.com", phone = "+447700900123" },
            travellers = new[] { new { type = "Adult", givenNames = "Ada", surname = "Lovelace", dateOfBirth = "1990-12-10", gender = "Female" } },
        });
        travellers.StatusCode.ShouldBe(HttpStatusCode.OK);
        return order;
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string url, string token, object? body = null, string? key = null)
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task ShouldBe(HttpResponseMessage response, string type, string? says = null)
    {
        var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!;
        (response.StatusCode, problem.Type).ShouldBe((HttpStatusCode.UnprocessableEntity, type));
        problem.Title.ShouldNotBeNullOrEmpty();
        problem.Title.ShouldContain(says ?? string.Empty);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
