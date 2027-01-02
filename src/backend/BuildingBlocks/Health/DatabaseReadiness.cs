using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace TravelBooking.BuildingBlocks.Health;

/// <summary>Each module registers its own database as something the Api needs before it is ready to serve.</summary>
public static class DatabaseReadiness
{
    /// <summary>Marks the checks that decide whether a host is ready, as opposed to merely running.</summary>
    public const string Tag = "ready";

    public static IServiceCollection AddDatabaseReadiness<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        services.AddHealthChecks().AddCheck<DatabaseCheck<TContext>>(
            typeof(TContext).Name, HealthStatus.Unhealthy, [Tag], TimeSpan.FromSeconds(3));
        return services;
    }

    private sealed class DatabaseCheck<TContext>(TContext db) : IHealthCheck
        where TContext : DbContext
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            await db.Database.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("The database does not answer.");
    }
}
