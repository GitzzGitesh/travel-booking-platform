using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>F-82: "running" and "ready" are two answers, and only the second depends on the databases.</summary>
public sealed class HealthTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    // Nothing listens on port 1.
    private const string _unreachable = "Server=127.0.0.1,1;Database=none;Integrated Security=false;User Id=none;Connect Timeout=1;Encrypt=false";

    [Fact]
    public async Task The_Api_is_ready_when_every_modules_database_answers()
    {
        using var ready = await Get(api, "/health/ready");

        ready.StatusCode.ShouldBe(HttpStatusCode.OK);
        ready.Headers.CacheControl!.NoStore.ShouldBeTrue();
        api.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Where(r => r.Tags.Contains("ready")).Select(r => r.Name).Distinct().Order()
            .ShouldBe(["AccessDbContext", "CustomersDbContext", "FlightsDbContext", "HotelsDbContext", "OrdersDbContext", "PaymentsDbContext", "PricingDbContext"]);
    }

    [Theory]
    [InlineData("Orders")]
    [InlineData("Pricing")]
    public async Task F82_one_database_down_is_not_ready_but_still_running(string database)
    {
        using var host = api.WithWebHostBuilder(builder => builder.UseSetting($"ConnectionStrings:{database}", _unreachable));

        using var ready = await Get(host, "/health/ready");
        using var running = await Get(host, "/health");

        ready.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await ready.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe("Unhealthy"); // no detail for an anonymous caller
        running.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static async Task<HttpResponseMessage> Get(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, string path)
    {
        using var client = host.CreateClient();
        return await client.GetAsync(path, TestContext.Current.CancellationToken);
    }
}
