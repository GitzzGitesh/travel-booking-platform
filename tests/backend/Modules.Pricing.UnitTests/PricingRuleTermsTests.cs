using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;
using static TravelBooking.Modules.Pricing.UnitTests.PricingTestData;

namespace TravelBooking.Modules.Pricing.UnitTests;

/// <summary>ADR 0038: terms are non-negative, in range, in the currency's minor units; hotel rules have no flight-only parts.</summary>
public sealed class PricingRuleTermsTests
{
    [Theory]
    [InlineData(-0.01, 0, 0, 0)]
    [InlineData(100.01, 0, 0, 0)]
    [InlineData(5.125, 0, 0, 0)]
    [InlineData(0, -1, 0, 0)]
    [InlineData(0, 0, -1, 0)]
    [InlineData(0, 0, 0, -1)]
    [InlineData(0, 10000.01, 0, 0)]
    [InlineData(0, 0, 10001, 0)]
    [InlineData(0, 1.005, 0, 0)]
    [InlineData(0, 0, 2.001, 0)]
    public void Terms_out_of_range_or_with_too_many_decimals_are_refused(double percent, double fixedMarkup, double perBooking, double perPassenger) =>
        PricingRuleTerms.Create(Scope(), (decimal)percent, (decimal)fixedMarkup, (decimal)perBooking, (decimal)perPassenger)
            .Error.ShouldBe(PricingError.InvalidTerms);

    [Fact]
    public void The_bounds_themselves_are_accepted() =>
        PricingRuleTerms.Create(Scope(), 100m, 10000m, 10000m, 10000m).IsSuccess.ShouldBeTrue();

    [Fact]
    public void Fixed_amounts_follow_the_currencys_minor_units()
    {
        PricingRuleTerms.Create(Scope(currency: "TND"), 0, 1.005m, 0, 0).IsSuccess.ShouldBeTrue();
        PricingRuleTerms.Create(Scope(currency: "TND"), 0, 1.0005m, 0, 0).Error.ShouldBe(PricingError.InvalidTerms);
        PricingRuleTerms.Create(Scope(currency: "JPY"), 0, 500m, 0, 0).IsSuccess.ShouldBeTrue();
        PricingRuleTerms.Create(Scope(currency: "JPY"), 0, 500.5m, 0, 0).Error.ShouldBe(PricingError.InvalidTerms);
    }

    [Fact]
    public void A_hotel_rule_has_no_per_passenger_fee()
    {
        var hotel = Scope(PricingProduct.Hotel);

        PricingRuleTerms.Create(hotel, 5, 10, 3, 1).Error.ShouldBe(PricingError.InvalidTerms);
        PricingRuleTerms.Create(hotel, 5, 10, 3, 0).IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData(PricingProduct.Hotel, "TUN", "CDG", null)]
    [InlineData(PricingProduct.Hotel, null, null, PricingCabin.Economy)]
    [InlineData(PricingProduct.Flight, "TUN", null, null)]
    [InlineData(PricingProduct.Flight, null, "CDG", null)]
    [InlineData(PricingProduct.Flight, "tun", "CDG", null)]
    [InlineData(PricingProduct.Flight, "TUN", "TUN", null)]
    [InlineData(PricingProduct.Flight, "TUNX", "CDG", null)]
    public void Scopes_outside_the_rules_are_refused(PricingProduct product, string? origin, string? destination, PricingCabin? cabin) =>
        PricingRuleScope.Create(product, "EUR", origin, destination, cabin).Error.ShouldBe(PricingError.InvalidTerms);

    [Fact]
    public void A_scope_needs_an_iso_currency() =>
        PricingRuleScope.Create(PricingProduct.Flight, "eur", null, null, null).Error.ShouldBe(PricingError.InvalidTerms);

    [Fact]
    public void A_flight_scope_may_name_a_route_and_a_cabin() =>
        PricingRuleScope.Create(PricingProduct.Flight, "EUR", "TUN", "CDG", PricingCabin.Business).IsSuccess.ShouldBeTrue();
}
