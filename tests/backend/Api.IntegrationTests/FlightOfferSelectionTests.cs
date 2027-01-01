using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Testcontainers.MsSql;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.Modules.Customers;
using TravelBooking.Modules.Customers.Infrastructure;
using TravelBooking.Modules.Flights.Infrastructure;
using TravelBooking.Modules.Notifications;
using TravelBooking.Modules.Orders;
using TravelBooking.Modules.Orders.Infrastructure;
using TravelBooking.Modules.Payments;
using TravelBooking.Modules.Payments.Infrastructure;
using TravelBooking.Modules.Pricing;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>The Api with a real SQL Server (Testcontainers), every module's migrations applied, and a controllable clock.</summary>
public sealed class SqlApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly MsSqlContainer _sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    /// <summary>F-06: while true, the pricing rules cannot be read (as if the Pricing database were down).</summary>
    internal bool PricingUnavailable { get; set; }

    /// <summary>The test database, for a second host (the Worker) that shares it.</summary>
    internal string ConnectionString => _sql.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _sql.StartAsync();
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<FlightsDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<TravelBooking.Modules.Hotels.Infrastructure.HotelsDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<CustomersDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<TravelBooking.Modules.Access.Infrastructure.AccessDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<TravelBooking.Modules.Notifications.Infrastructure.NotificationsDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<TravelBooking.Modules.Pricing.Infrastructure.PricingDbContext>().Database.MigrateAsync();

        // The mock payment provider's shared state (ADR 0032): the Api here, and any Worker host a test builds, use it.
        await scope.ServiceProvider.GetRequiredService<TravelBooking.Integrations.Payments.Mock.Persistence.MockPaymentsDbContext>().Database.MigrateAsync();
    }

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _sql.DisposeAsync();
    }

    internal async Task<int> CountSelections(Guid searchId)
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FlightsDbContext>().SelectedOffers.CountAsync(o => o.SearchId == searchId);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Flights", _sql.GetConnectionString());
        builder.UseSetting("ConnectionStrings:Hotels", _sql.GetConnectionString());
        builder.UseSetting("ConnectionStrings:Orders", _sql.GetConnectionString());
        builder.UseSetting("ConnectionStrings:Payments", _sql.GetConnectionString());
        builder.UseSetting("ConnectionStrings:Customers", _sql.GetConnectionString());
        builder.UseSetting("ConnectionStrings:Access", _sql.GetConnectionString());
        builder.UseSetting("ConnectionStrings:Notifications", _sql.GetConnectionString());
        builder.UseSetting("ConnectionStrings:Pricing", _sql.GetConnectionString());

        // Staff roles for the admin tests: one operations account; any other staff account holds none (ADR 0022).
        builder.UseSetting("Access:RoleAssignments:0:ObjectId", TestStaffTokens.Operations);
        builder.UseSetting("Access:RoleAssignments:0:Roles:0", "Operations");
        builder.UseSetting("Access:RoleAssignments:1:ObjectId", TestStaffTokens.Privacy);
        builder.UseSetting("Access:RoleAssignments:1:Roles:0", "Privacy");
        builder.UseSetting("Access:RoleAssignments:2:ObjectId", TestStaffTokens.Administrator);
        builder.UseSetting("Access:RoleAssignments:2:Roles:0", "Administrator");
        builder.UseSetting("Access:RoleAssignments:3:ObjectId", TestStaffTokens.SecondAdministrator);
        builder.UseSetting("Access:RoleAssignments:3:Roles:0", "Administrator");
        builder.UseSetting("Access:RoleAssignments:4:ObjectId", TestStaffTokens.ThirdAdministrator);
        builder.UseSetting("Access:RoleAssignments:4:Roles:0", "Administrator");
        builder.UseSetting("Access:RoleAssignments:5:ObjectId", TestStaffTokens.Legal);
        builder.UseSetting("Access:RoleAssignments:5:Roles:0", "Legal");
        builder.UseSetting("Access:RoleAssignments:6:ObjectId", TestStaffTokens.Finance);
        builder.UseSetting("Access:RoleAssignments:6:Roles:0", "Finance");
        builder.UseSetting("Access:RoleAssignments:7:ObjectId", TestStaffTokens.Commercial);
        builder.UseSetting("Access:RoleAssignments:7:Roles:0", "Commercial"); // ADR 0038: proposes pricing changes
        // Many tests here pay as the same customer: the per-customer attempt limit is tested on its own (unit, and
        // OrderPaymentAuthorizationTests for the per-order limit), so it does not cap unrelated tests.
        builder.UseSetting("Payments:AttemptLimits:MaxAttemptsPerCustomerPerDay", "10000");

        // A document key made for this run only (ADR 0020): real keys come from user-secrets / Key Vault, never Git.
        builder.UseSetting("Customers:DocumentEncryption:ActiveKeyId", "test-1");
        builder.UseSetting("Customers:DocumentEncryption:Keys:test-1", Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSwitchablePricing(() => PricingUnavailable);

            // The Worker's jobs, run explicitly by the tests: the scheduler itself is never started here.
            services.AddOrdersBackgroundJobs();
            services.AddPaymentsBackgroundJobs();
            services.AddPricingBackgroundJobs();
            services.AddCustomersBackgroundJobs();

            // The Worker's notices (ADR 0024), with the recording sender: the Api host itself never sends email.
            services.AddNotificationsModule(new ConfigurationBuilder().AddInMemoryCollection(
                [new KeyValuePair<string, string?>("ConnectionStrings:Notifications", _sql.GetConnectionString())]).Build());
            services.AddNotificationsBackgroundJobs();
            services.AddRecordingEmailSender();
            services.AddSingleton<BackgroundJobRunner>();

            // Customer tokens signed by the tests' own key (no identity-provider tenant exists yet, ADR 0008).
            services.UseTestCustomerTokens();
            services.UseTestStaffTokens();

            // The mock provider's notifications, signed the test's way (PaymentNotificationTests): maps the webhook endpoint.
            services.AddSingleton<TravelBooking.Modules.Payments.Ports.IPaymentNotifications, TestPaymentNotifications>();
        });
    }
}

/// <summary>
/// Selecting an offer (Phase 2, chunk 4; Option 2): search results are held in HybridCache under a searchId, and only
/// the selected offer is persisted, idempotently. Expired or unknown searches are F-02.
/// </summary>
public sealed class FlightOfferSelectionTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _searchUrl = "/api/v1/flights/searches";
    private const string _selectUrl = "/api/v1/flights/selected-offers";

    [Fact]
    public async Task Search_returns_a_search_id_and_unique_offer_ids()
    {
        var search = await Search();

        search.SearchId.ShouldNotBe(Guid.Empty);
        search.Offers.Select(o => o.OfferId).ShouldBeUnique();
        search.Offers.ShouldAllBe(o => o.OfferId != Guid.Empty);
    }

    [Fact]
    public async Task Selecting_an_offer_persists_only_that_offer_as_a_supplier_neutral_snapshot()
    {
        var search = await Search();
        var chosen = search.Offers[1];
        using var client = api.CreateClient();

        using var response = await client.PostAsJsonAsync(_selectUrl, new { search.SearchId, chosen.OfferId }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var selected = System.Text.Json.JsonSerializer.Deserialize<SelectedOffer>(body, System.Text.Json.JsonSerializerOptions.Web)!;
        selected.OfferId.ShouldBe(chosen.OfferId);
        selected.TotalPrice.ShouldBe(chosen.TotalPrice);
        body.ShouldNotContain("mock-", Case.Insensitive); // the adapter's offer token is never exposed
        (await api.CountSelections(search.SearchId)).ShouldBe(1);
    }

    [Fact]
    public async Task Selecting_the_same_offer_again_returns_the_stored_selection()
    {
        var search = await Search();
        using var client = api.CreateClient();

        using var first = await client.PostAsJsonAsync(_selectUrl, new { search.SearchId, search.Offers[0].OfferId }, TestContext.Current.CancellationToken);
        using var replay = await client.PostAsJsonAsync(_selectUrl, new { search.SearchId, search.Offers[0].OfferId }, TestContext.Current.CancellationToken);

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        replay.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Read<SelectedOffer>(replay)).SelectedOfferId.ShouldBe((await Read<SelectedOffer>(first)).SelectedOfferId);
    }

    [Fact]
    public async Task Parallel_duplicate_selections_create_exactly_one_snapshot()
    {
        var search = await Search();
        using var client = api.CreateClient();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            client.PostAsJsonAsync(_selectUrl, new { search.SearchId, search.Offers[2].OfferId }, TestContext.Current.CancellationToken)));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(5);
        var ids = await Task.WhenAll(responses.Select(async r => (await Read<SelectedOffer>(r)).SelectedOfferId));
        ids.Distinct().ShouldHaveSingleItem();
        (await api.CountSelections(search.SearchId)).ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task An_unknown_search_is_F02_offer_expired()
    {
        await ExpectOfferExpired(Guid.NewGuid(), Guid.NewGuid());
    }

    [Fact]
    public async Task An_offer_that_is_not_in_the_search_is_F02_offer_expired()
    {
        var search = await Search();

        await ExpectOfferExpired(search.SearchId, Guid.NewGuid());
    }

    [Fact]
    public async Task An_expired_offer_is_F02_offer_expired_and_nothing_is_stored()
    {
        var search = await Search();
        api.Clock.Advance(TimeSpan.FromMinutes(31)); // mock offers expire 30 minutes after the search

        await ExpectOfferExpired(search.SearchId, search.Offers[0].OfferId);
        (await api.CountSelections(search.SearchId)).ShouldBe(0);
    }

    [Theory]
    [InlineData("""{ }""")]
    [InlineData("""{ "searchId": "00000000-0000-0000-0000-000000000001" }""")]
    [InlineData("""{ "searchId": "not-a-guid", "offerId": "00000000-0000-0000-0000-000000000001" }""")]
    public async Task Incomplete_selections_are_rejected(string json)
    {
        using var client = api.CreateClient();
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(_selectUrl, content, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private async Task ExpectOfferExpired(Guid searchId, Guid offerId)
    {
        using var client = api.CreateClient();
        using var response = await client.PostAsJsonAsync(_selectUrl, new { searchId, offerId }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe((HttpStatusCode)422);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken);
        problem!.Type.ShouldBe("offer-expired");
        problem.Extensions.ShouldContainKey("traceId");
    }

    private async Task<SearchResult> Search()
    {
        using var client = api.CreateClient();
        var departure = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(30).ToString("yyyy-MM-dd");
        using var response = await client.PostAsJsonAsync(_searchUrl, new { origin = "LHR", destination = "JFK", departureDate = departure }, TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await Read<SearchResult>(response);
    }

    private static async Task<T> Read<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(System.Text.Json.JsonSerializerOptions.Web, TestContext.Current.CancellationToken))!;

    private sealed record Money(string Amount, string Currency);

    private sealed record Offer(Guid OfferId, Money TotalPrice);

    private sealed record SearchResult(Guid SearchId, IReadOnlyList<Offer> Offers);

    private sealed record SelectedOffer(Guid SelectedOfferId, Guid SearchId, Guid OfferId, Money TotalPrice);
}
