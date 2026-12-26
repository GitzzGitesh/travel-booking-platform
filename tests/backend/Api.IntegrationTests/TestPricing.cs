using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Pricing.Application;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// For Api tests without a database that search or price offers (ADR 0038): pricing that finds no rules, so every offer
/// has zero markup and zero fee, as an empty Pricing schema would give. Tests about pricing itself use the real module
/// with SQL (<see cref="SqlApiFactory"/>), or no Pricing database at all (fail closed: 503).
/// </summary>
internal sealed class NoPricingRules : ICustomerPricing
{
    public Task<IReadOnlyList<PriceCharges>> PriceAsync(IReadOnlyList<PriceRequest> requests, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PriceCharges>>([.. requests.Select(request =>
        {
            var zero = new Money(0m, request.SupplierTotal.Currency);
            return new PriceCharges(request.SupplierTotal, zero, request.Breakdown is { } breakdown ? [.. breakdown.Select(_ => zero)] : [], zero, null, null);
        })]);
}

/// <summary>The real pricing, or the failure it raises when its rules cannot be read (F-06), as the test chooses.</summary>
internal sealed class SwitchablePricing(ICustomerPricing real, Func<bool> unavailable) : ICustomerPricing
{
    public Task<IReadOnlyList<PriceCharges>> PriceAsync(IReadOnlyList<PriceRequest> requests, CancellationToken cancellationToken) =>
        unavailable() ? throw new PricingUnavailableException(new InvalidOperationException("The test made the pricing rules unreadable.")) : real.PriceAsync(requests, cancellationToken);
}

internal static class TestPricing
{
    public static IServiceCollection AddSwitchablePricing(this IServiceCollection services, Func<bool> unavailable) =>
        services.AddScoped<ICustomerPricing>(provider => new SwitchablePricing(ActivatorUtilities.CreateInstance<CustomerPricing>(provider), unavailable));

    public static IServiceCollection AddNoPricingRules(this IServiceCollection services) => services.AddScoped<ICustomerPricing, NoPricingRules>();

    public static WebApplicationFactory<Program> WithNoPricingRules(this WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddNoPricingRules()));
}
