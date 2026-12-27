using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// The OpenAPI document is the API contract (api-design rules). Any change to it must be reviewed and committed
/// as src/backend/Hosts/Api/openapi.v1.json. To accept a reviewed change, run the tests with UPDATE_OPENAPI_SNAPSHOT=1.
/// </summary>
public sealed class OpenApiContractTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string _documentUrl = "/openapi/v1.json";

    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // The customer contract, and the staff contract admin-web's client is generated from (ADR 0023).
    [Theory]
    [InlineData("v1")]
    [InlineData("admin-v1")]
    public async Task Document_matches_the_committed_snapshot(string document)
    {
        using var client = factory.CreateClient();
        var actual = Normalize(await client.GetStringAsync($"/openapi/{document}.json", TestContext.Current.CancellationToken));
        var snapshotPath = Path.Combine(RepositoryRoot(), "src", "backend", "Hosts", "Api", $"openapi.{document}.json");

        if (Environment.GetEnvironmentVariable("UPDATE_OPENAPI_SNAPSHOT") == "1")
        {
            Environment.GetEnvironmentVariable("CI").ShouldBeNullOrEmpty("The contract snapshot must never be rewritten in CI.");
            await File.WriteAllTextAsync(snapshotPath, actual, TestContext.Current.CancellationToken);
        }

        var expected = File.Exists(snapshotPath)
            ? Normalize(await File.ReadAllTextAsync(snapshotPath, TestContext.Current.CancellationToken))
            : string.Empty;

        actual.ShouldBe(expected, "The OpenAPI contract changed. Review it, then rerun with UPDATE_OPENAPI_SNAPSHOT=1 and commit the snapshot.");
    }

    [Fact]
    public async Task Validation_constraints_and_problem_responses_are_documented()
    {
        using var client = factory.CreateClient();
        var document = JsonNode.Parse(await client.GetStringAsync(_documentUrl, TestContext.Current.CancellationToken))!;

        var request = document["components"]!["schemas"]!["FlightSearchRequest"]!["properties"]!;
        request["origin"]!["pattern"]!.GetValue<string>().ShouldBe("^[A-Z]{3}$");
        request["adults"]!["minimum"]!.GetValue<int>().ShouldBe(1);
        request["adults"]!["maximum"]!.GetValue<int>().ShouldBe(9);
        document["components"]!["schemas"]!["CabinClass"]!["enum"]!.AsArray().Select(v => v!.GetValue<string>())
            .ShouldBe(["Economy", "PremiumEconomy", "Business", "First"]);

        var responses = document["paths"]!["/api/v1/flights/searches"]!["post"]!["responses"]!.AsObject();
        responses.Select(r => r.Key).ShouldBe(["200", "400", "422", "429", "502", "503"], ignoreOrder: true);
        foreach (var status in new[] { "400", "422", "429", "502", "503" })
        {
            responses[status]!["content"]!.AsObject().ShouldContainKey("application/problem+json");
        }
    }

    // The generated client names its functions after operationId (ADR 0013). A missing id would get a
    // path-derived fallback name, and adding one later would rename the client function and break callers.
    [Fact]
    public async Task Every_operation_has_a_unique_operation_id()
    {
        using var client = factory.CreateClient();
        var document = JsonNode.Parse(await client.GetStringAsync(_documentUrl, TestContext.Current.CancellationToken))!;

        var operations = document["paths"]!.AsObject()
            .SelectMany(path => path.Value!.AsObject().Select(operation => (Route: $"{operation.Key.ToUpperInvariant()} {path.Key}", Id: operation.Value?["operationId"]?.GetValue<string>())))
            .ToList();

        operations.ShouldNotBeEmpty();
        operations.Where(o => string.IsNullOrWhiteSpace(o.Id)).Select(o => o.Route).ShouldBeEmpty();
        operations.Select(o => o.Id).ShouldBeUnique();
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    [InlineData("Prod")]
    public async Task Document_is_served_only_in_development(string environment)
    {
        using var host = factory.WithWebHostBuilder(b => b.UseEnvironmentWithPayments(environment));
        using var client = host.CreateClient();

        using var response = await client.GetAsync(_documentUrl, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static string Normalize(string json) =>
        JsonNode.Parse(json)!.ToJsonString(_indented).ReplaceLineEndings("\n") + "\n";

    // Recorded at build time (Api.IntegrationTests.csproj), so the test works whatever the output location
    // (for example --artifacts-path outside the repository). Falls back to walking up from the output directory.
    private static string RepositoryRoot()
    {
        var recorded = typeof(OpenApiContractTests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>()
            .SingleOrDefault(a => a.Key == "RepositoryRoot")?.Value;
        if (recorded is not null && File.Exists(Path.Combine(recorded, "TravelBooking.slnx")))
        {
            return recorded;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TravelBooking.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (TravelBooking.slnx) not found.");
    }
}
