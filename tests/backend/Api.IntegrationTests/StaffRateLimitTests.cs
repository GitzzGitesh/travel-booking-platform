using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// The staff API's limits: each signed-in staff member by our staff id, whatever address they share with colleagues, and
/// before that the address, so requests without a valid sign-in are cut too. Every request here comes from one address.
/// </summary>
public sealed class StaffRateLimitTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _session = "/api/admin/v1/session";

    [Fact]
    public async Task A_busy_staff_member_is_limited_while_a_colleague_at_the_same_address_continues()
    {
        // The anonymous limit no longer applies to signed-in staff: here it would refuse the second request.
        using var host = Limited(new() { ["RateLimiting:Staff:PermitLimit"] = "2", ["RateLimiting:Anonymous:PermitLimit"] = "1" });

        (await Get(host, TestStaffTokens.For(TestStaffTokens.Operations))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Get(host, TestStaffTokens.For(TestStaffTokens.Operations))).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var limited = await Get(host, TestStaffTokens.For(TestStaffTokens.Operations)); // a new token, the same person
        using var colleague = await Get(host, TestStaffTokens.For(TestStaffTokens.Finance));

        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter.ShouldNotBeNull();
        (await limited.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken))!.Type.ShouldBe("rate-limited");
        colleague.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Requests_without_a_valid_sign_in_are_limited_by_address()
    {
        using var host = Limited(new() { ["RateLimiting:StaffAddresses:PermitLimit"] = "2" });

        (await Get(host, null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Get(host, "not-a-token")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Get(host, null)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Staff_sign_in_keeps_the_tighter_address_limit()
    {
        using var host = Limited(new() { ["RateLimiting:Anonymous:PermitLimit"] = "1" });

        (await Get(host, null, "/sign-in")).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable); // no tenant here
        (await Get(host, null, "/sign-in")).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    private WebApplicationFactory<Program> Limited(Dictionary<string, string?> settings) =>
        api.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(settings)));

    private static async Task<HttpResponseMessage> Get(WebApplicationFactory<Program> host, string? token, string path = "")
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, _session + path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
