using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;

namespace TravelBooking.Modules.Pricing.Application;

/// <summary>
/// <see cref="ICustomerPricing"/> (ADR 0038): one read of the active rules for every product and currency asked about, then
/// the pure <see cref="PriceCalculator"/>. No cache, so an approved change applies to the next price at once. Fails closed:
/// any failure to read the rules becomes <see cref="PricingUnavailableException"/>, never zero charges.
/// </summary>
internal sealed class CustomerPricing(IPricingStore store) : ICustomerPricing
{
    public async Task<IReadOnlyList<PriceCharges>> PriceAsync(IReadOnlyList<PriceRequest> requests, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
        {
            return [];
        }

        IReadOnlyList<PricingRule> rules;
        try
        {
            rules = await store.FindActiveRulesAsync(
                [.. requests.Select(r => r.Product).Distinct()], [.. requests.Select(r => r.SupplierTotal.Currency.Value).Distinct(StringComparer.Ordinal)], cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new PricingUnavailableException(exception);
        }

        return [.. requests.Select(request => PriceCalculator.Calculate(request, PriceCalculator.Match(request, rules)))];
    }
}
