using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;

namespace TravelBooking.Modules.Pricing.UnitTests;

internal static class PricingTestData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    public static Money Eur(decimal amount) => new(amount, new CurrencyCode("EUR"));

    public static Money Tnd(decimal amount) => new(amount, new CurrencyCode("TND"));

    public static PricingRuleScope Scope(PricingProduct product = PricingProduct.Flight, string currency = "EUR", string? origin = null, string? destination = null, PricingCabin? cabin = null) =>
        PricingRuleScope.Create(product, currency, origin, destination, cabin).Value;

    public static PricingRuleTerms Terms(PricingRuleScope scope, decimal percent = 0, decimal fixedMarkup = 0, decimal perBooking = 0, decimal perPassenger = 0) =>
        PricingRuleTerms.Create(scope, percent, fixedMarkup, perBooking, perPassenger).Value;

    public static PricingRule Rule(PricingRuleScope scope, PricingRuleTerms terms) => PricingRule.Create(scope, terms, Guid.NewGuid(), Now);

    public static PricingChange Proposal(
        PricingChangeKind kind, PricingRuleScope scope, PricingRuleTerms? terms, Guid? ruleId = null, int? baseVersion = null, string requestedBy = "maker",
        string objectId = "0c0de000-0000-4000-8000-0000000000b1", DateTimeOffset? at = null) =>
        PricingChange.Propose(kind, scope, terms, ruleId, baseVersion, "TICKET-1", requestedBy, objectId, Guid.NewGuid().ToString("N"), "fingerprint", at ?? Now);
}
