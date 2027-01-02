using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TravelBooking.BuildingBlocks.Health;

namespace TravelBooking.Api;

/// <summary>
/// Two questions, for two reactions. <c>/health</c>: is the process running (restart it if not)? It never asks the
/// database, so a database outage does not restart every instance. <c>/health/ready</c>: do the databases answer (send no
/// traffic if not)? Both are anonymous and say only Healthy or Unhealthy; which database failed is logged.
/// </summary>
internal static class ApiHealth
{
    public static IServiceCollection AddApiHealth(this IServiceCollection services)
    {
        services.AddHealthChecks();
        services.AddSingleton<Readiness>();
        return services;
    }

    public static void MapApiHealth(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapGet("/health/ready", async (Readiness readiness, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return await readiness.IsReady(http.RequestAborted)
                ? Results.Text("Healthy")
                : Results.Text("Unhealthy", statusCode: StatusCodes.Status503ServiceUnavailable);
        }).AllowAnonymous().ExcludeFromDescription();
    }

    /// <summary>
    /// One check at a time, its answer kept for five seconds: an anonymous caller cannot turn requests into database work,
    /// and the probe is never refused by a rate limit.
    /// </summary>
    internal sealed class Readiness(HealthCheckService checks) : IDisposable
    {
        private static readonly TimeSpan _keep = TimeSpan.FromSeconds(5);
        private readonly SemaphoreSlim _gate = new(1, 1);
        private long _checkedAt;
        private bool? _ready;

        public async Task<bool> IsReady(CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (_ready is not { } ready || TimeProvider.System.GetElapsedTime(_checkedAt) >= _keep)
                {
                    // Not the caller's token: a caller that hangs up must not count as a failed check.
                    var report = await checks.CheckHealthAsync(check => check.Tags.Contains(DatabaseReadiness.Tag), CancellationToken.None);
                    ready = report.Status == HealthStatus.Healthy;
                    _ready = ready;
                    _checkedAt = TimeProvider.System.GetTimestamp();
                }

                return ready;
            }
            finally
            {
                _gate.Release();
            }
        }

        public void Dispose() => _gate.Dispose();
    }
}
