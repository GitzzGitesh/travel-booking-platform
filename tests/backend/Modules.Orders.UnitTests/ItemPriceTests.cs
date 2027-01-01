using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>
/// An order item's price make-up (ADR 0038): the supplier's net price, our markup and our fee add up to the customer's
/// total; any change to a part needs a newly accepted quote (F-05); the refund formula (F-09).
/// </summary>
public sealed class ItemPriceTests
{
    private static readonly CurrencyCode _xts = OrderTests.Price.Currency;
    private static readonly TransitionContext _system = new(OrderTests.Now.AddMinutes(1), "system", "trace-1");

    private static Money M(decimal amount, CurrencyCode? currency = null) => new(amount, currency ?? _xts);

    [Fact]
    public void The_parts_add_up_to_the_total_and_the_fare_is_everything_but_the_fee()
    {
        var price = OrderTests.MarkedUp;

        (price.Total, price.Fare).ShouldBe((M(270m), M(258m)));
        (price.RuleId, price.RuleVersion).ShouldBe((OrderTests.RuleId, (int?)3));
    }

    [Fact]
    public void A_price_with_negative_parts_mixed_currencies_or_half_a_rule_is_refused()
    {
        Should.Throw<ArgumentException>(() => ItemPrice.Of(M(240m), M(-1m), M(0m)));
        Should.Throw<ArgumentException>(() => ItemPrice.Of(M(240m), M(0m), M(-0.01m)));
        Should.Throw<ArgumentException>(() => ItemPrice.Of(M(-240m), M(0m), M(0m)));
        Should.Throw<ArgumentException>(() => ItemPrice.Of(M(240m), M(1m, new CurrencyCode("EUR")), M(0m)));
        Should.Throw<ArgumentException>(() => ItemPrice.Of(M(240m), M(1m), M(0m), Guid.NewGuid(), null));
        Should.Throw<ArgumentException>(() => ItemPrice.Of(M(240m), M(1m), M(0m), null, 1));
    }

    // ---------- A promo code's discount (ADR 0054) ----------

    [Fact]
    public void A_discount_comes_off_the_total_only_and_is_not_a_repricing()
    {
        var price = OrderTests.MarkedUp.WithDiscount(M(27m));

        (price.Total, price.BeforeDiscount, price.Fare, price.Supplier).ShouldBe((M(243m), M(270m), M(258m), M(240m)));
        price.SameAmountsAs(OrderTests.MarkedUp).ShouldBeTrue();
        price.Describe().ShouldBe($"supplier 240 + markup 18 + service fee 12 - discount 27 = 243 XTS (rule {OrderTests.RuleId} v3)");
        price.WithDiscount(M(0m)).ShouldBe(OrderTests.MarkedUp);
    }

    [Fact]
    public void A_discount_never_reaches_the_price_is_never_negative_and_is_in_its_currency()
    {
        Should.Throw<ArgumentException>(() => OrderTests.MarkedUp.WithDiscount(M(270m)));
        Should.Throw<ArgumentException>(() => OrderTests.MarkedUp.WithDiscount(M(-1m)));
        Should.Throw<ArgumentException>(() => OrderTests.MarkedUp.WithDiscount(M(1m, new CurrencyCode("EUR"))));
        ItemPrice.WithoutCharges(M(0m)).WithDiscount(M(0m)).Total.ShouldBe(M(0m));
    }

    [Theory]
    [InlineData(240, 0, true, 243)] // everything back: exactly what was paid
    [InlineData(120, 0, true, 127)] // half the fare: 120 + 9 + 12 = 141, less 27 x 141/270 = 14.10 (no minor units: 14)
    [InlineData(240, 0, false, 232)] // the fee kept: 258, less 27 x 258/270 = 25.8 (26)
    [InlineData(240, 300, true, 0)] // never negative
    [InlineData(0, 0, false, 0)]
    public void F151_a_refund_takes_the_discount_off_in_proportion(decimal supplierRefund, decimal cancellationFee, bool refundServiceFee, decimal expected)
    {
        var jpy = new CurrencyCode("JPY");
        var price = ItemPrice.Of(M(240m, jpy), M(18m, jpy), M(12m, jpy)).WithDiscount(M(27m, jpy));

        price.CustomerRefund(supplierRefund, M(cancellationFee, jpy), refundServiceFee).ShouldBe(expected);
    }

    [Fact]
    public void F151_the_discounts_of_several_items_add_up()
    {
        var sum = ItemPrice.Sum([OrderTests.MarkedUp.WithDiscount(M(27m)), OrderTests.MarkedUp]);

        (sum.Discount, sum.Total).ShouldBe((M(27m), M(513m)));
        sum.CustomerRefund(480m, M(0m), refundServiceFee: true).ShouldBe(513m);
    }

    [Fact]
    public void F153_a_discount_changes_only_while_the_item_awaits_payment_and_is_on_the_timeline()
    {
        var order = OrderTests.NewOrder(price: OrderTests.MarkedUp);
        var (item, redemption) = (order.Items[0], Guid.NewGuid());

        order.ApplyDiscount(item.Id, "SUMMER10", redemption, M(27m), _system).IsSuccess.ShouldBeTrue();
        var entries = order.Timeline.Count;
        order.ApplyDiscount(item.Id, "SUMMER10", redemption, M(27m), _system).IsSuccess.ShouldBeTrue(); // the same again: a no-op
        order.Timeline.Count.ShouldBe(entries);
        order.Timeline[^1].Reason.ShouldStartWith("Promo code SUMMER10 applied. Priced: supplier 240");
        (order.Total, item.PromoCode, item.PromoRedemptionId).ShouldBe((M(243m), "SUMMER10", (Guid?)redemption));

        order.RemoveDiscount(item.Id, "removed by the customer", _system).IsSuccess.ShouldBeTrue();
        order.RemoveDiscount(item.Id, "removed by the customer", _system).IsSuccess.ShouldBeTrue();
        order.Timeline.Count.ShouldBe(entries + 1);
        (order.Total, item.PromoCode, item.PromoRedemptionId).ShouldBe((M(270m), null, (Guid?)null));

        order.ApplyDiscount(item.Id, "SUMMER10", redemption, M(27m), _system);
        order.StartBooking("payment-1", _system).IsSuccess.ShouldBeTrue();
        order.ApplyDiscount(item.Id, "WINTER20", redemption, M(54m), _system).Error.ShouldBeOfType<OrderTransitionError.Illegal>();
        order.RemoveDiscount(item.Id, "too late", _system).Error.ShouldBeOfType<OrderTransitionError.Illegal>();
        order.ApplyDiscount(Guid.NewGuid(), "WINTER20", redemption, M(54m), _system).Error.ShouldBeOfType<OrderTransitionError.ItemNotFound>();
        order.Total.ShouldBe(M(243m));
    }

    [Fact]
    public void An_item_keeps_its_price_parts_and_its_total_is_the_customer_total()
    {
        var order = OrderTests.NewOrder(price: OrderTests.MarkedUp);
        var item = order.Items[0];

        (item.AgreedPrice, item.SupplierPrice, item.Markup, item.ServiceFee).ShouldBe((M(270m), M(240m), M(18m), M(12m)));
        (item.PricingRuleId, item.PricingRuleVersion).ShouldBe((OrderTests.RuleId, (int?)3));
        item.Price.ShouldBe(OrderTests.MarkedUp);
        order.Total.ShouldBe(M(270m));
    }

    [Fact]
    public void The_timeline_records_the_price_composition_on_creation()
    {
        var order = OrderTests.NewOrder(price: OrderTests.MarkedUp);

        order.Timeline[0].Reason.ShouldBe(
            $"Order created from a confirmed flight selection. Priced: supplier 240 + markup 18 + service fee 12 = 270 XTS (rule {OrderTests.RuleId} v3)");
    }

    [Fact]
    public void F05_a_changed_fee_without_a_new_quote_is_refused_even_at_the_same_total()
    {
        var order = OrderTests.NewOrder(price: OrderTests.MarkedUp);
        var item = order.Items[0];

        // Only the fee changed (the supplier's price is the same): a quote is needed.
        order.RefreshOffer(item.Id, ItemPrice.Of(M(240m), M(18m), M(15m), OrderTests.RuleId, 4), OrderTests.Now.AddMinutes(40), null, _system)
            .Error.ShouldBeOfType<OrderTransitionError.PriceNotAccepted>();
        // The same total, split differently: still a repricing.
        order.RefreshOffer(item.Id, ItemPrice.Of(M(240m), M(15m), M(15m), OrderTests.RuleId, 4), OrderTests.Now.AddMinutes(40), null, _system)
            .Error.ShouldBeOfType<OrderTransitionError.PriceNotAccepted>();

        item.Price.ShouldBe(OrderTests.MarkedUp);
    }

    [Fact]
    public void F05_an_accepted_quote_adopts_every_part_and_records_it()
    {
        var order = OrderTests.NewOrder(price: OrderTests.MarkedUp);
        var item = order.Items[0];
        var consent = new PriceConsent(Guid.NewGuid(), OrderTests.Now);
        var repriced = ItemPrice.Of(M(240m), M(18m), M(15m), OrderTests.RuleId, 4);

        order.RefreshOffer(item.Id, repriced, OrderTests.Now.AddMinutes(40), consent, _system).IsSuccess.ShouldBeTrue();

        (item.AgreedPrice, item.ServiceFee, item.PricingRuleVersion, item.AcceptedPriceQuoteId).ShouldBe((M(273m), M(15m), (int?)4, (Guid?)consent.AcceptedPriceQuoteId));
        order.Timeline[^1].Reason.ShouldBe(
            $"Agreed price changed to 273 XTS (quote {consent.AcceptedPriceQuoteId}, accepted {consent.AcceptedAt:O}). Priced: supplier 240 + markup 18 + service fee 15 = 273 XTS (rule {OrderTests.RuleId} v4)");
    }

    [Fact]
    public void The_same_amounts_under_a_new_rule_version_are_not_a_repricing()
    {
        var order = OrderTests.NewOrder(price: OrderTests.MarkedUp);
        var item = order.Items[0];
        var entries = order.Timeline.Count;

        order.RefreshOffer(item.Id, ItemPrice.Of(M(240m), M(18m), M(12m), OrderTests.RuleId, 9), OrderTests.Now.AddMinutes(40), null, _system).IsSuccess.ShouldBeTrue();

        item.Price.ShouldBe(OrderTests.MarkedUp); // what the customer agreed to, with its rule
        order.Timeline.Count.ShouldBe(entries);
    }

    [Theory]
    // supplier refund, fee, refund the service fee -> customer refund
    [InlineData(240, 0, true, 270)] // everything back
    [InlineData(120, 0, true, 141)] // half the supplier's price: half the markup (9), and the fee
    [InlineData(120, 10, true, 131)] // less our cancellation fee
    [InlineData(120, 0, false, 129)] // the service fee kept
    [InlineData(500, 0, true, 270)] // never more than the supplier's price, so never more than was paid
    [InlineData(0, 20, false, 0)] // never negative
    public void F09_the_refund_is_the_supplier_refund_with_its_share_of_the_markup_and_the_fee_less_ours(
        int supplierRefund, int cancellationFee, bool refundServiceFee, int expected) =>
        OrderTests.MarkedUp.CustomerRefund(supplierRefund, M(cancellationFee), refundServiceFee).ShouldBe(expected);

    [Theory]
    [InlineData(270, 0, 270)]
    [InlineData(216, 10, 206)]
    [InlineData(5, 10, 0)]
    [InlineData(400, 10, 260)]
    public void F09_with_no_markup_and_no_fee_the_refund_is_the_previous_formula(int supplierRefund, int fee, int expected)
    {
        var price = ItemPrice.WithoutCharges(OrderTests.Price);

        // ADR 0027 §3: the supplier's refund (never more than was paid) less our fee, never negative.
        var previous = Math.Max(0, Math.Min(supplierRefund, OrderTests.Price.Amount) - fee);

        price.CustomerRefund(supplierRefund, M(fee), refundServiceFee: true).ShouldBe(previous);
        price.CustomerRefund(supplierRefund, M(fee), refundServiceFee: false).ShouldBe(previous);
        previous.ShouldBe(expected);
    }

    [Fact]
    public void F09_the_markup_share_is_rounded_once_to_the_currency_minor_units()
    {
        var tnd = new CurrencyCode("TND");
        var price = ItemPrice.Of(M(300m, tnd), M(10m, tnd), M(0m, tnd));

        // 10 × 100 / 300 = 3.3333…: 3.333 in TND (3 decimals), half away from zero.
        price.CustomerRefund(100m, M(0m, tnd), refundServiceFee: true).ShouldBe(103.333m);
    }

    [Fact]
    public void A_refund_fee_in_another_currency_is_refused() =>
        Should.Throw<ArgumentException>(() => OrderTests.MarkedUp.CustomerRefund(100m, M(1m, new CurrencyCode("EUR")), true));

    [Fact]
    public void Several_items_add_up_part_by_part()
    {
        var sum = ItemPrice.Sum([OrderTests.MarkedUp, ItemPrice.Of(M(100m), M(5m), M(2m))]);

        (sum.Supplier, sum.Markup, sum.ServiceFee, sum.Total).ShouldBe((M(340m), M(23m), M(14m), M(377m)));
    }

    [Fact]
    public void A_hotel_rate_terms_apply_to_what_was_paid_less_a_kept_service_fee()
    {
        var item = OrderTests.NewOrder(price: OrderTests.MarkedUp).Items[0];

        (item.TermsRefundBase(refundServiceFee: true), item.TermsRefundBase(refundServiceFee: false)).ShouldBe((270m, 258m));
    }
}
