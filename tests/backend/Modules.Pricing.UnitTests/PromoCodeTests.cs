using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;
using static TravelBooking.Modules.Pricing.UnitTests.PricingTestData;

namespace TravelBooking.Modules.Pricing.UnitTests;

/// <summary>Promo codes (ADR 0054): terms, the one discount computation, and every transition of a code and of its uses.</summary>
public sealed class PromoCodeTests
{
    private const string _proposer = "maker";
    private const string _proposerAccount = "0c0de000-0000-4000-8000-0000000000b1";
    private const string _checker = "checker";
    private const string _checkerAccount = "0c0de000-0000-4000-8000-0000000000b2";

    internal static PromoTerms Terms(
        PromoDiscountKind kind = PromoDiscountKind.Percent, decimal value = 10m, string currency = "EUR", PromoProduct product = PromoProduct.Any, decimal? cap = null,
        decimal? minimum = null, int maxUses = 100, int perCustomer = 1) =>
        PromoTerms.Create(product, currency, kind, value, cap, minimum, Now.AddDays(-1), Now.AddDays(30), maxUses, perCustomer)!;

    internal static PromoCode Code(PromoCodeStatus status = PromoCodeStatus.Active, string code = "SUMMER10", PromoTerms? terms = null, bool listed = false)
    {
        var promo = PromoCode.Propose(code, terms ?? Terms(), "TICKET-1", _proposer, _proposerAccount, Guid.NewGuid().ToString("N"), "fingerprint", Now, listed);
        switch (status)
        {
            case PromoCodeStatus.Active or PromoCodeStatus.Retired:
                promo.Approve(_checker, _checkerAccount, "TICKET-2", Now).IsSuccess.ShouldBeTrue();
                break;
            case PromoCodeStatus.Rejected:
                promo.Reject(_checker, _checkerAccount, "TICKET-2", Now).IsSuccess.ShouldBeTrue();
                break;
            case PromoCodeStatus.Withdrawn:
                promo.Withdraw(_proposer, "TICKET-2", Now).IsSuccess.ShouldBeTrue();
                break;
            case PromoCodeStatus.Lapsed:
                promo.Lapse(Now.AddDays(8)).IsSuccess.ShouldBeTrue();
                break;
        }

        if (status is PromoCodeStatus.Retired)
        {
            promo.Retire(_checker, Now).IsSuccess.ShouldBeTrue();
        }

        promo.Status.ShouldBe(status);
        return promo;
    }

    // ---------- Terms ----------

    [Theory]
    [InlineData("Percent", 0, null, null, 1, 1)] // no discount
    [InlineData("Percent", 100, null, null, 1, 1)] // free
    [InlineData("Percent", 10.005, null, null, 1, 1)] // 2 decimals
    [InlineData("Percent", 10, 0.0, null, 1, 1)]
    [InlineData("Fixed", 0, null, null, 1, 1)]
    [InlineData("Fixed", 10.005, null, null, 1, 1)] // EUR: 2 decimals
    [InlineData("Fixed", 10001, null, null, 1, 1)]
    [InlineData("Fixed", 10, 5.0, null, 1, 1)] // a cap is for a percent
    [InlineData("Fixed", 10, null, 0.0, 1, 1)]
    [InlineData("Fixed", 10, null, null, 0, 1)]
    [InlineData("Fixed", 10, null, null, 1, 0)]
    [InlineData("Fixed", 10, null, null, 1, 2)] // more per customer than in total
    public void Terms_out_of_range_are_refused(string kind, double value, double? cap, double? minimum, int maxUses, int perCustomer) =>
        PromoTerms.Create(PromoProduct.Any, "EUR", Enum.Parse<PromoDiscountKind>(kind), (decimal)value, (decimal?)cap, (decimal?)minimum, Now, Now.AddDays(1), maxUses, perCustomer)
            .ShouldBeNull();

    [Fact]
    public void Terms_need_a_known_currency_and_dates_in_order()
    {
        PromoTerms.Create(PromoProduct.Any, "eur", PromoDiscountKind.Fixed, 10m, null, null, Now, Now.AddDays(1), 1, 1).ShouldBeNull();
        PromoTerms.Create(PromoProduct.Any, "EUR", PromoDiscountKind.Fixed, 10m, null, null, Now, Now, 1, 1).ShouldBeNull();
    }

    [Theory]
    [InlineData(" summer-10 ", "SUMMER-10")]
    [InlineData("ABC", null)]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU", null)]
    [InlineData("SUMMER 10", null)]
    [InlineData("ÉTÉ2027", null)]
    [InlineData(null, null)]
    public void A_code_is_normalised_or_refused(string? typed, string? expected) => PromoCode.Normalise(typed).ShouldBe(expected);

    // ---------- The discount ----------

    [Fact]
    public void A_percent_is_rounded_once_half_away_from_zero_to_the_currency_minor_units()
    {
        PromoCalculator.Discount(Terms(value: 12.5m), PricingProduct.Flight, Eur(100.20m)).Value.ShouldBe(Eur(12.53m)); // 12.525
        PromoCalculator.Discount(Terms(value: 10m, currency: "TND"), PricingProduct.Flight, Tnd(270.625m)).Value.ShouldBe(Tnd(27.063m)); // 27.0625
    }

    [Fact]
    public void A_cap_limits_a_percent_and_a_fixed_amount_is_given_as_it_is()
    {
        PromoCalculator.Discount(Terms(value: 50m, cap: 20m), PricingProduct.Flight, Eur(100m)).Value.ShouldBe(Eur(20m));
        PromoCalculator.Discount(Terms(PromoDiscountKind.Fixed, 15m), PricingProduct.Hotel, Eur(100m)).Value.ShouldBe(Eur(15m));
    }

    [Fact]
    public void A_discount_is_refused_for_another_product_or_currency_too_small_a_price_or_the_whole_price()
    {
        PromoCalculator.Discount(Terms(product: PromoProduct.Hotel), PricingProduct.Flight, Eur(100m)).Error.ShouldBe(PromoRejection.ProductNotCovered);
        PromoCalculator.Discount(Terms(), PricingProduct.Flight, Tnd(100m)).Error.ShouldBe(PromoRejection.CurrencyNotCovered); // never converted
        PromoCalculator.Discount(Terms(minimum: 100m), PricingProduct.Flight, Eur(99.99m)).Error.ShouldBe(PromoRejection.MinimumSpendNotMet);
        PromoCalculator.Discount(Terms(minimum: 100m), PricingProduct.Flight, Eur(100m)).IsSuccess.ShouldBeTrue();
        PromoCalculator.Discount(Terms(PromoDiscountKind.Fixed, 100m), PricingProduct.Flight, Eur(100m)).Error.ShouldBe(PromoRejection.CoversWholePrice);
        PromoCalculator.Discount(Terms(value: 0.01m), PricingProduct.Flight, Eur(1m)).Error.ShouldBe(PromoRejection.MinimumSpendNotMet); // rounds to nothing
    }

    // ---------- A code's transitions ----------

    public static TheoryData<string, string> Transitions()
    {
        var data = new TheoryData<string, string>();
        foreach (var from in Enum.GetNames<PromoCodeStatus>())
        {
            foreach (var to in Enum.GetNames<PromoCodeStatus>().Where(t => t != nameof(PromoCodeStatus.Proposed)))
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Transitions))]
    public void Only_a_proposal_is_decided_and_only_an_active_code_is_retired(string fromName, string toName)
    {
        var (from, to) = (Enum.Parse<PromoCodeStatus>(fromName), Enum.Parse<PromoCodeStatus>(toName));
        var code = Code(from);
        var revision = code.Revision;

        var result = to switch
        {
            PromoCodeStatus.Active => code.Approve(_checker, _checkerAccount, "TICKET-3", Now),
            PromoCodeStatus.Rejected => code.Reject(_checker, _checkerAccount, "TICKET-3", Now),
            PromoCodeStatus.Withdrawn => code.Withdraw(_proposer, "TICKET-3", Now),
            PromoCodeStatus.Lapsed => code.Lapse(Now.AddDays(8)),
            _ => code.Retire(_checker, Now),
        };

        var legal = to is PromoCodeStatus.Retired ? from is PromoCodeStatus.Active : from is PromoCodeStatus.Proposed;
        result.IsSuccess.ShouldBe(legal);
        (code.Status, code.Revision).ShouldBe(legal ? (to, revision + 1) : (from, revision));
        if (!legal)
        {
            result.Error.ShouldBe(PromoCodeError.IllegalState);
        }
    }

    [Theory]
    [InlineData(_proposer, _checkerAccount)] // the same staff id
    [InlineData(_checker, "0C0DE000-0000-4000-8000-0000000000B1")] // the same account under another staff id
    public void F152_nobody_decides_their_own_proposal(string staffId, string objectId)
    {
        var code = Code(PromoCodeStatus.Proposed);

        code.Approve(staffId, objectId, "TICKET-3", Now).Error.ShouldBe(PromoCodeError.SelfApproval);
        code.Reject(staffId, objectId, "TICKET-3", Now).Error.ShouldBe(PromoCodeError.SelfApproval);
        code.Status.ShouldBe(PromoCodeStatus.Proposed);
    }

    [Fact]
    public void F152_a_proposal_is_not_approved_after_seven_days_nor_withdrawn_by_someone_else()
    {
        var code = Code(PromoCodeStatus.Proposed);

        code.Lapse(Now.AddDays(7)).Error.ShouldBe(PromoCodeError.IllegalState); // not yet
        code.Approve(_checker, _checkerAccount, "TICKET-3", Now.AddDays(7).AddTicks(1)).Error.ShouldBe(PromoCodeError.Expired);
        code.Withdraw(_checker, "TICKET-3", Now).Error.ShouldBe(PromoCodeError.WithdrawalOnly);
        code.Status.ShouldBe(PromoCodeStatus.Proposed);
    }

    [Fact]
    public void A_code_is_open_only_while_active_in_its_dates_and_not_fully_used()
    {
        var code = Code(terms: Terms(maxUses: 1));

        code.IsOpen(Now.AddDays(-1)).ShouldBeTrue();
        code.IsOpen(Now.AddDays(-1).AddTicks(-1)).ShouldBeFalse();
        code.IsOpen(Now.AddDays(30)).ShouldBeFalse();
        Code(PromoCodeStatus.Proposed).IsOpen(Now).ShouldBeFalse();
        Code(PromoCodeStatus.Retired).IsOpen(Now).ShouldBeFalse();
        PromoRedemption.Reserve(code, Guid.NewGuid(), 1, "cust-1", Eur(5m), Now);
        code.IsOpen(Now).ShouldBeFalse();
    }

    // ---------- A use's transitions ----------

    [Fact]
    public void A_reserved_use_counts_until_it_is_released_once()
    {
        var code = Code();
        var use = PromoRedemption.Reserve(code, Guid.NewGuid(), 1, "cust-1", Eur(5m), Now);
        (use.Status, code.UsesHeld).ShouldBe((PromoRedemptionStatus.Reserved, 1));

        use.Release(code, Now).ShouldBeTrue();
        use.Release(code, Now).ShouldBeFalse();
        (use.Status, code.UsesHeld).ShouldBe((PromoRedemptionStatus.Released, 0));
    }

    [Fact]
    public void A_redeemed_use_stays_counted_and_is_never_released()
    {
        var code = Code();
        var use = PromoRedemption.Reserve(code, Guid.NewGuid(), 1, "cust-1", Eur(5m), Now);

        use.Redeem(code, Now).ShouldBeTrue();
        use.Redeem(code, Now).ShouldBeFalse();
        use.Release(code, Now).ShouldBeFalse();
        (use.Status, code.UsesHeld).ShouldBe((PromoRedemptionStatus.Redeemed, 1));
        Should.Throw<InvalidOperationException>(() => use.Requote(code, code, 2, Eur(6m)));
    }

    [Fact]
    public void A_released_use_redeemed_by_a_late_settlement_is_counted_again()
    {
        var code = Code();
        var use = PromoRedemption.Reserve(code, Guid.NewGuid(), 1, "cust-1", Eur(5m), Now);
        use.Release(code, Now);

        use.Redeem(code, Now).ShouldBeTrue();
        (use.Status, code.UsesHeld).ShouldBe((PromoRedemptionStatus.Redeemed, 1));
    }

    [Fact]
    public void Another_code_takes_the_place_of_the_one_held()
    {
        var (first, second) = (Code(), Code(code: "WINTER20"));
        var use = PromoRedemption.Reserve(first, Guid.NewGuid(), 3, "cust-1", Eur(5m), Now);

        use.Requote(first, second, 2, Eur(7m));

        (first.UsesHeld, second.UsesHeld, use.PromoCodeId, use.DiscountAmount, use.OrderRevision).ShouldBe((0, 1, second.Id, 7m, 3)); // never an older revision
    }
}
