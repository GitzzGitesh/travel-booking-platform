using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Pricing.Domain;

/// <summary>
/// The customer price (ADR 0038), pure: one rule per request, never stacked, and each customer-facing amount rounded once,
/// half away from zero, to the currency's minor units (ADR 0010).
/// <list type="bullet">
/// <item>Flights with a breakdown: per passenger of each entry, round(percent × fare + fixed); the markup is their sum times the counts.</item>
/// <item>Flights without one: round(percent × total + fixed × passengers).</item>
/// <item>Hotels: round(percent × prepaid total + fixed), per stay.</item>
/// <item>Service fee: per booking + per passenger × passengers (infants count); hotels have no per-passenger fee.</item>
/// </list>
/// No rule in the request's currency: zero markup and zero fee (never converted).
/// </summary>
internal static class PriceCalculator
{
    /// <summary>The most specific active rule matching the request: route and cabin, then route, then cabin, then the default.</summary>
    public static PricingRule? Match(PriceRequest request, IEnumerable<PricingRule> rules) =>
        rules.Where(r => r.IsActive && r.Scope.Matches(request)).MaxBy(r => r.Scope.Specificity);

    public static PriceCharges Calculate(PriceRequest request, PricingRule? rule)
    {
        var currency = request.SupplierTotal.Currency;
        var zero = new Money(0, currency);
        if (rule is null)
        {
            return new(request.SupplierTotal, zero, [.. (request.Breakdown ?? []).Select(_ => zero)], zero, null, null);
        }

        if (!rule.Scope.Matches(request))
        {
            throw new ArgumentException("The rule does not apply to this request.", nameof(rule));
        }

        var terms = rule.Terms;
        var rate = terms.MarkupPercent / 100m;
        IReadOnlyList<Money> perPerson = [.. (request.Breakdown ?? []).Select(p => Round(rate * p.PerPersonFare.Amount + terms.MarkupFixed, currency))];
        var markup = request.Breakdown is { } breakdown
            ? new Money(breakdown.Select((p, i) => perPerson[i].Amount * p.Count).Sum(), currency)
            : Round(rate * request.SupplierTotal.Amount + (terms.MarkupFixed * request.Passengers), currency);
        var fee = Round(terms.ServiceFeePerBooking + (request.Product is PricingProduct.Flight ? terms.ServiceFeePerPassenger * request.Passengers : 0), currency);
        return new(request.SupplierTotal, markup, perPerson, fee, rule.Id, rule.Version);
    }

    private static Money Round(decimal amount, CurrencyCode currency) => new Money(amount, currency).RoundToMinorUnits();
}
