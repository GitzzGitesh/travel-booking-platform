using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Flights.UnitTests;

/// <summary>
/// A deterministic stand-in for the Pricing module (ADR 0038): no rules (zero charges) by default, a fixed markup per
/// passenger and a fixed fee per booking when set, or unreadable rules (fail closed). Records every request.
/// </summary>
internal sealed class FakeCustomerPricing : ICustomerPricing
{
    public static readonly Guid RuleId = Guid.Parse("0c0de000-0000-4000-8000-00000000b1e0");

    /// <summary>Markup per passenger (on every breakdown entry, or times the passengers without one); null: no rule.</summary>
    public decimal? MarkupPerPassenger { get; set; }

    public decimal ServiceFee { get; set; }

    public int RuleVersion { get; set; } = 1;

    /// <summary>The rules cannot be read: every call throws, as the real module does.</summary>
    public bool Unavailable { get; set; }

    public List<PriceRequest> Requests { get; } = [];

    public int Calls { get; private set; }

    public Task<IReadOnlyList<PriceCharges>> PriceAsync(IReadOnlyList<PriceRequest> requests, CancellationToken cancellationToken)
    {
        Calls++;
        Requests.AddRange(requests);
        if (Unavailable)
        {
            throw new PricingUnavailableException(new InvalidOperationException("The pricing rules could not be read (test)."));
        }

        return Task.FromResult<IReadOnlyList<PriceCharges>>([.. requests.Select(Price)]);
    }

    private PriceCharges Price(PriceRequest request)
    {
        var currency = request.SupplierTotal.Currency;
        if (MarkupPerPassenger is not { } perPassenger)
        {
            var zero = new Money(0m, currency);
            return new PriceCharges(request.SupplierTotal, zero, request.Breakdown is { } none ? [.. none.Select(_ => zero)] : [], zero, null, null);
        }

        var perPerson = new Money(perPassenger, currency);
        return new PriceCharges(
            request.SupplierTotal,
            new Money(perPassenger * request.Passengers, currency),
            request.Breakdown is { } breakdown ? [.. breakdown.Select(_ => perPerson)] : [],
            new Money(ServiceFee, currency),
            RuleId,
            RuleVersion);
    }
}
