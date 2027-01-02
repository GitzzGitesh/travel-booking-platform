using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Customers.Application;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// What a customer keeps on their account (ADR 0062), over HTTP with a real SQL Server: wishlist, price alerts, read
/// notices, default traveller, deletion request, wallet, and the devices they are signed in on. F-165 to F-167.
/// </summary>
public sealed class AccountListsTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _me = "/api/v1/customers/me";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("GET", "wishlist")]
    [InlineData("PUT", "wishlist/6f1f0b52-6a3b-4f0e-9a41-1f6c1f2b7a10")]
    [InlineData("DELETE", "wishlist/6f1f0b52-6a3b-4f0e-9a41-1f6c1f2b7a10")]
    [InlineData("GET", "price-alerts")]
    [InlineData("PUT", "price-alerts/6f1f0b52-6a3b-4f0e-9a41-1f6c1f2b7a10")]
    [InlineData("DELETE", "price-alerts/6f1f0b52-6a3b-4f0e-9a41-1f6c1f2b7a10")]
    [InlineData("GET", "devices")]
    [InlineData("DELETE", "devices/6f1f0b52-6a3b-4f0e-9a41-1f6c1f2b7a10")]
    [InlineData("GET", "read-notices")]
    [InlineData("PUT", "read-notices")]
    [InlineData("PUT", "travellers/6f1f0b52-6a3b-4f0e-9a41-1f6c1f2b7a10/default")]
    [InlineData("GET", "deletion-request")]
    [InlineData("PUT", "deletion-request")]
    [InlineData("DELETE", "deletion-request")]
    [InlineData("GET", "wallet")]
    public async Task Every_account_list_needs_a_signed_in_customer(string method, string path)
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), $"{_me}/{path}") { Content = JsonContent.Create(new { }) };

        (await client.SendAsync(request, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_same_flight_is_saved_once_with_the_first_price_and_only_its_owner_sees_or_removes_it()
    {
        using var owner = Customer();
        using var other = Customer();
        var saves = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => owner.PutAsJsonAsync($"{_me}/wishlist/{Guid.NewGuid()}", Flight("421.500"), Ct)));

        saves.ShouldAllBe(s => s.StatusCode == HttpStatusCode.OK);
        (await owner.PutAsJsonAsync($"{_me}/wishlist/{Guid.NewGuid()}", Flight("300"), Ct)).EnsureSuccessStatusCode();
        var item = (await Json(owner, "wishlist")).GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        item.GetProperty("price").GetProperty("amount").GetString().ShouldBe("421.5");
        (await Json(other, "wishlist")).GetProperty("items").GetArrayLength().ShouldBe(0);

        var id = item.GetProperty("itemId").GetGuid();
        (await other.DeleteAsync($"{_me}/wishlist/{id}", Ct)).EnsureSuccessStatusCode();
        (await Json(owner, "wishlist")).GetProperty("items").GetArrayLength().ShouldBe(1); // not theirs to remove
        (await owner.DeleteAsync($"{_me}/wishlist/{id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Json(owner, "wishlist")).GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Theory]
    [InlineData("-1", "a=1")]
    [InlineData("1e9", "a=1")]
    [InlineData("10", "a=<script>")]
    public async Task A_malformed_wishlist_item_is_refused(string price, string search)
    {
        using var client = Customer();

        (await client.PutAsJsonAsync($"{_me}/wishlist/{Guid.NewGuid()}", Flight(price, search), Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task One_alert_per_route_and_dates_keeps_its_start_price_and_takes_a_new_target()
    {
        using var client = Customer();
        using var first = await client.PutAsJsonAsync($"{_me}/price-alerts/{Guid.NewGuid()}", Alert("400", "350"), Ct);
        using var again = await client.PutAsJsonAsync($"{_me}/price-alerts/{Guid.NewGuid()}", Alert("390", "300"), Ct);
        using var sameAirport = await client.PutAsJsonAsync($"{_me}/price-alerts/{Guid.NewGuid()}", Alert("390", "300", "TUN"), Ct);
        using var zero = await client.PutAsJsonAsync($"{_me}/price-alerts/{Guid.NewGuid()}", Alert("390", "0.00"), Ct);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        sameAirport.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        zero.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var alert = (await Json(client, "price-alerts")).GetProperty("alerts").EnumerateArray().ShouldHaveSingleItem();
        alert.GetProperty("startPrice").GetProperty("amount").GetString().ShouldBe("400");
        alert.GetProperty("targetPrice").GetProperty("amount").GetString().ShouldBe("300");
    }

    [Fact]
    public async Task Alerts_stop_at_the_limit()
    {
        using var client = Customer();
        for (var day = 1; day <= 10; day++)
        {
            (await client.PutAsJsonAsync($"{_me}/price-alerts/{Guid.NewGuid()}", Alert("400", "350", day: day), Ct)).EnsureSuccessStatusCode();
        }

        using var oneMore = await client.PutAsJsonAsync($"{_me}/price-alerts/{Guid.NewGuid()}", Alert("400", "350", day: 11), Ct);

        oneMore.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await oneMore.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldBe("account-list-limit");
    }

    [Fact]
    public async Task Notices_read_twice_are_kept_once_and_a_bad_key_is_refused()
    {
        using var client = Customer();
        var keys = new { keys = new[] { "booking:1:Confirmed", "booking:1:Confirmed" } };

        (await client.PutAsJsonAsync($"{_me}/read-notices", keys, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PutAsJsonAsync($"{_me}/read-notices", keys, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PutAsJsonAsync($"{_me}/read-notices", new { keys = new[] { "a b" } }, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PutAsJsonAsync($"{_me}/read-notices", new { keys = new string?[] { null } }, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await Json(client, "read-notices")).GetProperty("keys").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task There_is_one_default_traveller_listed_first_and_never_another_customers()
    {
        using var client = Customer();
        using var other = Customer();
        var wording = (await Json(client, "travellers")).GetProperty("consentWording").GetProperty("version").GetString();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        foreach (var id in new[] { first, second })
        {
            (await client.PutAsJsonAsync($"{_me}/travellers/{id}",
                new { givenNames = "Ada", surname = "Test", dateOfBirth = "1990-01-01", gender = "Female", consentWordingVersion = wording }, Ct)).EnsureSuccessStatusCode();
        }

        (await client.PutAsync($"{_me}/travellers/{second}/default", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PutAsync($"{_me}/travellers/{first}/default", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await other.PutAsync($"{_me}/travellers/{second}/default", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var travellers = (await Json(client, "travellers")).GetProperty("travellers").EnumerateArray().ToList();
        travellers[0].GetProperty("travellerId").GetGuid().ShouldBe(first);
        travellers.Select(t => t.GetProperty("isDefault").GetBoolean()).ShouldBe([true, false]);
    }

    [Fact]
    public async Task Asking_to_delete_the_account_is_recorded_once_and_can_be_withdrawn()
    {
        using var client = Customer();
        using var first = await client.PutAsync($"{_me}/deletion-request", null, Ct);
        using var again = await client.PutAsync($"{_me}/deletion-request", null, Ct);

        var asked = (await Json(client, "deletion-request")).GetProperty("requestedAt").GetString();
        asked.ShouldNotBeNull();
        (await again.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("requestedAt").GetString().ShouldBe(asked);
        (await client.DeleteAsync($"{_me}/deletion-request", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Json(client, "deletion-request")).GetProperty("requestedAt").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task The_wallet_is_example_data_in_development_and_not_offered_in_production()
    {
        using var client = Customer();
        var wallet = await Json(client, "wallet?total=1000.5&currency=TND");

        wallet.GetProperty("available").GetBoolean().ShouldBe(api.Services.GetRequiredService<ICustomerWallet>() is SampleCustomerWallet);
        new NoCustomerWallet().Find("anyone").ShouldBeNull();
        (await client.GetAsync($"{_me}/wallet?total=-5&currency=TND", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Signing_a_device_out_ends_its_session_at_once_and_only_its_owner_can()
    {
        using var host = api.WithWebHostBuilder(b => b.UseSetting("Authentication:CustomerSession:DevelopmentSignIn", "true"));
        var account = Guid.NewGuid();
        using var laptop = await SignedIn(host, account, "Mozilla/5.0 (Windows NT 10.0) Chrome/140.0 Safari/537.36");
        using var phone = await SignedIn(host, account, "Mozilla/5.0 (iPhone) Version/19.0 Mobile Safari/604.1");
        using var stranger = await SignedIn(host, Guid.NewGuid(), null);

        var devices = (await Json(laptop, "devices")).GetProperty("devices").EnumerateArray().ToList();
        devices.Count.ShouldBe(2);
        devices.Single(d => d.GetProperty("current").GetBoolean()).GetProperty("name").GetString().ShouldBe("Chrome on Windows");
        var phoneId = devices.Single(d => !d.GetProperty("current").GetBoolean()).GetProperty("deviceId").GetGuid();

        (await stranger.DeleteAsync($"{_me}/devices/{phoneId}", Ct)).EnsureSuccessStatusCode();
        (await phone.GetAsync(_me, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK); // not the stranger's to end
        (await laptop.DeleteAsync($"{_me}/devices/{phoneId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await phone.GetAsync(_me, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await laptop.GetAsync(_me, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await laptop.PostAsync("/api/v1/session/sign-out", null, Ct)).EnsureSuccessStatusCode();
        using var back = await SignedIn(host, account, null);
        (await Json(back, "devices")).GetProperty("devices").GetArrayLength().ShouldBe(1); // signing out forgets the device
    }

    private static object Flight(string price, string search = "from=TUN&to=CDG&depart=2027-02-14") => new
    {
        product = "Flight",
        matchKey = "TU716@2027-02-14T08:00|Light",
        title = "TUN to CDG",
        detail = "Sun 14 Feb, TU 716",
        search,
        priceAmount = price,
        priceCurrency = "TND",
    };

    private static object Alert(string start, string target, string to = "CDG", int day = 14) => new
    {
        origin = "TUN",
        destination = to,
        departureDate = $"2027-02-{day:00}",
        startAmount = start,
        targetAmount = target,
        currency = "TND",
    };

    private HttpClient Customer()
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow));
        return client;
    }

    private static async Task<HttpClient> SignedIn(WebApplicationFactory<Program> host, Guid account, string? userAgent)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = true });
        client.DefaultRequestHeaders.Add(CustomerIdentity.CsrfHeader, "1");
        if (userAgent is not null)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
        }

        (await client.PostAsJsonAsync("/api/v1/session/development-sign-in", new { objectId = account.ToString("D") }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<JsonElement> Json(HttpClient client, string path) =>
        await client.GetFromJsonAsync<JsonElement>($"{_me}/{path}", Ct);
}
