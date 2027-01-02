using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace TravelBooking.BuildingBlocks.Http;

/// <summary>
/// The limit on a signed-in staff member's requests, by our staff id: colleagues behind one office address do not use up
/// each other's. It runs as an endpoint filter, after authorization. <see cref="RateLimitPolicies.StaffAddresses"/> still
/// runs first, per address, so a flood of requests without a valid sign-in is cut before authentication.
/// </summary>
public sealed class StaffRequestLimiter(PartitionedRateLimiter<string> limiter) : IDisposable
{
    internal RateLimitLease Acquire(string staffId) => limiter.AttemptAcquire(staffId);

    public void Dispose() => limiter.Dispose();
}

public static class StaffRequestLimits
{
    /// <summary>Limits every request to these endpoints per signed-in staff member; 429 when exceeded.</summary>
    public static TBuilder RequireStaffRequestLimit<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.User.StaffId() is not { } staffId)
            {
                return await next(context); // sign-in only: authorization has refused anyone else
            }

            using var lease = http.RequestServices.GetRequiredService<StaffRequestLimiter>().Acquire(staffId);
            return lease.IsAcquired ? await next(context) : CustomerWriteLimits.Refused(http, lease);
        });
}
