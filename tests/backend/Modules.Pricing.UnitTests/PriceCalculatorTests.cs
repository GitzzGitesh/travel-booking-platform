using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;
using static TravelBooking.Modules.Pricing.UnitTests.PricingTestData;

namespace TravelBooking.Modules.Pricing.UnitTests;

/// <summary>ADR 0038: matching (F-07) and the customer price computation, rounded once to minor units (ADR 0010).</summary>
public sealed class PriceCalculatorTests
{
    private static PriceRequest Flight(Money total, int passengers = 1, string origin = "TUN", string destination = "CDG", PricingCabin? cabin = PricingCabin.Economy,
        IReadOnlyList<PricedPassengerFare>? breakdown = null) =>
        PriceRequest.ForFlight(total, passengers, origin, destination, cabin, breakdown);

    [Fact]
    public void Without_a_rule_there_is_no_markup_and_no_fee()
    {
        var request = Flight(Eur(200), 2, breakdown: [new(2, Eur(100))]);

        var charges = PriceCalculator.Calculate(request, PriceCalculator.Match(request, []));

        (charges.Markup, charges.ServiceFee, charges.CustomerTotal, charges.RuleId, charges.RuleVersion).ShouldBe((Eur(0), Eur(0), Eur(200), (Guid?)null, (int?)null));
        charges.PerPersonMarkups.ShouldBe([Eur(0)]);
    }

    [Fact]
    public void A_rule_in_another_currency_never_applies()
    {
        var gbp = Scope(currency: "GBP");
        var request = Flight(Eur(200));

        PriceCalculator.Match(request, [Rule(gbp, Terms(gbp, percent: 10, perBooking: 5))]).ShouldBeNull();
    }

    [Fact]
    public void A_rule_for_the_other_product_never_applies()
    {
        var hotel = Scope(PricingProduct.Hotel);

        PriceCalculator.Match(Flight(Eur(200)), [Rule(hotel, Terms(hotel, percent: 10))]).ShouldBeNull();
    }

    [Fact]
    public void The_most_specific_rule_wins_route_and_cabin_then_route_then_cabin_then_default()
    {
        var byDefault = Rule(Scope(), Terms(Scope()));
        var byCabin = Rule(Scope(cabin: PricingCabin.Economy), Terms(Scope()));
        var byRoute = Rule(Scope(origin: "TUN", destination: "CDG"), Terms(Scope()));
        var byBoth = Rule(Scope(origin: "TUN", destination: "CDG", cabin: PricingCabin.Economy), Terms(Scope()));
        var request = Flight(Eur(100));

        PriceCalculator.Match(request, [byDefault, byCabin, byRoute, byBoth]).ShouldBe(byBoth);
        PriceCalculator.Match(request, [byDefault, byCabin, byRoute]).ShouldBe(byRoute);
        PriceCalculator.Match(request, [byDefault, byCabin]).ShouldBe(byCabin);
        PriceCalculator.Match(request, [byDefault]).ShouldBe(byDefault);
        PriceCalculator.Match(Flight(Eur(100), cabin: PricingCabin.Business), [byDefault, byCabin]).ShouldBe(byDefault);
        PriceCalculator.Match(Flight(Eur(100), cabin: null), [byDefault, byCabin]).ShouldBe(byDefault);
    }

    [Fact]
    public void A_route_rule_matches_its_outbound_direction_only()
    {
        var route = Rule(Scope(origin: "TUN", destination: "CDG"), Terms(Scope(), percent: 5));

        PriceCalculator.Match(Flight(Eur(100), origin: "TUN", destination: "CDG"), [route]).ShouldBe(route);
        PriceCalculator.Match(Flight(Eur(100), origin: "CDG", destination: "TUN"), [route]).ShouldBeNull();
    }

    [Fact]
    public void A_retired_rule_never_applies()
    {
        var rule = Rule(Scope(), Terms(Scope(), percent: 5));
        rule.Retire(Guid.NewGuid(), Now);

        PriceCalculator.Match(Flight(Eur(100)), [rule]).ShouldBeNull();
    }

    [Fact]
    public void Per_person_markups_are_rounded_and_summed_times_the_counts()
    {
        var scope = Scope();
        var rule = Rule(scope, Terms(scope, percent: 3.33m, fixedMarkup: 1.5m, perBooking: 2, perPassenger: 1.25m));
        // 2 adults at 123.45, 1 child at 99.99, 1 infant at 10.00: 356.89 in all.
        var request = Flight(Eur(356.89m), 4, breakdown: [new(2, Eur(123.45m)), new(1, Eur(99.99m)), new(1, Eur(10m))]);

        var charges = PriceCalculator.Calculate(request, rule);

        // 3.33% of 123.45 = 4.110885 + 1.5 = 5.610885 -> 5.61; of 99.99 = 3.329667 + 1.5 -> 4.83; of 10 = 0.333 + 1.5 -> 1.83.
        charges.PerPersonMarkups.ShouldBe([Eur(5.61m), Eur(4.83m), Eur(1.83m)]);
        charges.Markup.ShouldBe(Eur((5.61m * 2) + 4.83m + 1.83m));
        charges.ServiceFee.ShouldBe(Eur(2 + (1.25m * 4))); // infants count as passengers
        (charges.RuleId, charges.RuleVersion).ShouldBe((rule.Id, 1));
    }

    [Fact]
    public void The_lines_add_up_exactly_to_the_customer_total()
    {
        var scope = Scope(currency: "TND");
        var rule = Rule(scope, Terms(scope, percent: 7.77m, fixedMarkup: 0.333m, perBooking: 5.5m, perPassenger: 0.125m));
        var request = Flight(Tnd(1000.003m), 3, breakdown: [new(2, Tnd(333.334m)), new(1, Tnd(333.335m))]);

        var charges = PriceCalculator.Calculate(request, rule);

        var lines = request.Breakdown!.Select((p, i) => (p.PerPersonFare.Amount + charges.PerPersonMarkups[i].Amount) * p.Count).Sum() + charges.ServiceFee.Amount;
        lines.ShouldBe(charges.CustomerTotal.Amount);
        charges.CustomerTotal.ShouldBe(request.SupplierTotal + charges.Markup + charges.ServiceFee);
        charges.PerPersonMarkups.ShouldAllBe(m => m.IsInMinorUnits());
    }

    [Fact]
    public void Without_a_breakdown_the_markup_is_on_the_total_plus_the_fixed_part_per_passenger()
    {
        var scope = Scope();
        var rule = Rule(scope, Terms(scope, percent: 2.5m, fixedMarkup: 3));

        var charges = PriceCalculator.Calculate(Flight(Eur(301.30m), 2), rule);

        charges.Markup.ShouldBe(Eur(13.53m)); // 7.5325 + 6 = 13.5325 -> 13.53
        charges.PerPersonMarkups.ShouldBeEmpty();
    }

    [Fact]
    public void Tnd_rounds_to_three_decimals_half_away_from_zero()
    {
        var scope = Scope(currency: "TND");
        var rule = Rule(scope, Terms(scope, percent: 0.5m));

        PriceCalculator.Calculate(Flight(Tnd(100.001m)), rule).Markup.ShouldBe(Tnd(0.500m)); // 0.500005 -> 0.500
        PriceCalculator.Calculate(Flight(Tnd(100.1m)), rule).Markup.ShouldBe(Tnd(0.501m)); // 0.5005 -> 0.501 (half away from zero, not to even)
    }

    [Fact]
    public void Jpy_rounds_to_whole_yen()
    {
        var scope = Scope(currency: "JPY");
        var rule = Rule(scope, Terms(scope, percent: 2.5m));

        PriceCalculator.Calculate(Flight(new Money(10020, new CurrencyCode("JPY"))), rule).Markup.ShouldBe(new Money(251, new CurrencyCode("JPY"))); // 250.5 -> 251
    }

    [Fact]
    public void A_hotel_is_marked_up_on_its_prepaid_total_with_a_fixed_part_per_stay()
    {
        var scope = Scope(PricingProduct.Hotel);
        var rule = Rule(scope, Terms(scope, percent: 10, fixedMarkup: 4, perBooking: 6));

        // Only the prepaid total is priced: fees payable at the property are never part of the request.
        var charges = PriceCalculator.Calculate(PriceRequest.ForHotel(Eur(480)), rule);

        (charges.Markup, charges.ServiceFee, charges.CustomerTotal).ShouldBe((Eur(52), Eur(6), Eur(538)));
        charges.PerPersonMarkups.ShouldBeEmpty();
    }

    [Fact]
    public void A_breakdown_that_does_not_add_up_is_refused()
    {
        Should.Throw<ArgumentException>(() => Flight(Eur(200), 2, breakdown: [new(2, Eur(99))]));
        Should.Throw<ArgumentException>(() => Flight(Eur(200), 3, breakdown: [new(2, Eur(100))]));
        Should.Throw<ArgumentException>(() => Flight(Eur(200), 2, breakdown: [new(2, Tnd(100))]));
    }
}
