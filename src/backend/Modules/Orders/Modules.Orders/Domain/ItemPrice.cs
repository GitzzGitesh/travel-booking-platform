using System.Globalization;
using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Orders.Domain;

/// <summary>
/// How an order item's price is made up (ADR 0038): the supplier's net price, our markup and our service fee, which add
/// up exactly to the customer's total, in one currency, with the pricing rule (and its version) that set the charges, or
/// none when both are zero. A promo code's discount (ADR 0054) comes off that. The supplier is only ever sent and checked against <see cref="Supplier"/>; the customer pays
/// <see cref="Total"/>. Supplier and markup are Internal data: customers only see the fare (supplier + markup) and the fee.
/// </summary>
internal sealed record ItemPrice
{
    private ItemPrice(Money supplier, Money markup, Money serviceFee, Money discount, Guid? ruleId, int? ruleVersion)
    {
        Supplier = supplier;
        Markup = markup;
        ServiceFee = serviceFee;
        Discount = discount;
        RuleId = ruleId;
        RuleVersion = ruleVersion;
    }

    public Money Supplier { get; }

    public Money Markup { get; }

    public Money ServiceFee { get; }

    /// <summary>A promo code's discount (ADR 0054); zero without one. Otherwise below the price it comes off.</summary>
    public Money Discount { get; }

    public Guid? RuleId { get; }

    public int? RuleVersion { get; }

    public CurrencyCode Currency => Supplier.Currency;

    /// <summary>What the customer pays: the supplier's price plus our markup and fee, less the discount.</summary>
    public Money Total => BeforeDiscount - Discount;

    /// <summary>The price without a promo code: what a discount is computed on.</summary>
    public Money BeforeDiscount => Supplier + Markup + ServiceFee;

    /// <summary>What the customer sees as the fare: everything but the service fee.</summary>
    public Money Fare => Supplier + Markup;

    /// <summary>A price made of these parts. Throws when they are negative, in more than one currency, or name half a rule.</summary>
    public static ItemPrice Of(Money supplier, Money markup, Money serviceFee, Guid? ruleId = null, int? ruleVersion = null)
    {
        if (supplier.Amount < 0 || markup.Amount < 0 || serviceFee.Amount < 0)
        {
            throw new ArgumentException("An item's price parts are never negative.");
        }

        if (supplier.Currency != markup.Currency || supplier.Currency != serviceFee.Currency)
        {
            throw new ArgumentException("An item's price parts are in one currency (no FX).");
        }

        if (ruleId is null != ruleVersion is null)
        {
            throw new ArgumentException("A pricing rule is identified by its id and version together.", nameof(ruleVersion));
        }

        return new ItemPrice(supplier, markup, serviceFee, new Money(0m, supplier.Currency), ruleId, ruleVersion);
    }

    /// <summary>This price with a discount (zero for none) in place of any it has. Throws unless the customer still pays something.</summary>
    public ItemPrice WithDiscount(Money discount) =>
        discount.Amount < 0 || (discount.Amount > 0 && discount.Amount >= BeforeDiscount.Amount) || discount.Currency != Currency
            ? throw new ArgumentException("A discount is in the price's currency, and below the price.", nameof(discount))
            : new ItemPrice(Supplier, Markup, ServiceFee, discount, RuleId, RuleVersion);

    /// <summary>A price with no markup and no fee (no rule applied, or an item from before ADR 0038): the total is the supplier's.</summary>
    public static ItemPrice WithoutCharges(Money total) => Of(total, new Money(0m, total.Currency), new Money(0m, total.Currency));

    /// <summary>
    /// The same amounts in every part (the rule that set them may differ): anything else is a repricing, which needs the
    /// customer's newly accepted quote (F-01, F-05). The discount is not part of it: checkout computes it again (F-149).
    /// </summary>
    public bool SameAmountsAs(ItemPrice other) => Supplier == other.Supplier && Markup == other.Markup && ServiceFee == other.ServiceFee;

    /// <summary>
    /// What the customer gets back when the supplier refunds us <paramref name="supplierRefund"/> (ADR 0038, extending
    /// ADR 0027 §3): the supplier's refund (never more than its price), our markup in the same proportion, our service fee
    /// when <paramref name="refundServiceFee"/>, less our cancellation fee; never negative, never more than was paid.
    /// With no markup and no fee it is the previous formula: the supplier's refund less the fee. A discount (ADR 0054) comes
    /// off in the proportion of the price that is refunded, so a full refund is exactly what was paid.
    /// </summary>
    public decimal CustomerRefund(decimal supplierRefund, Money cancellationFee, bool refundServiceFee)
    {
        if (cancellationFee.Currency != Currency)
        {
            throw new ArgumentException("The cancellation fee is in another currency (no FX).", nameof(cancellationFee));
        }

        var supplier = Math.Min(Math.Max(0, supplierRefund), Supplier.Amount);
        var markup = Supplier.Amount == 0 ? 0 : new Money(Markup.Amount * supplier / Supplier.Amount, Currency).RoundToMinorUnits().Amount;
        var fee = refundServiceFee ? ServiceFee.Amount : 0;

        // With no charges this is exactly the previous formula, digit for digit (adding stored zeros would change the
        // amount's scale, so they are not added); with them, never more than was paid.
        var refunded = markup == 0 && fee == 0 ? supplier : supplier + markup + fee;
        if (Discount.Amount > 0)
        {
            refunded -= new Money(Discount.Amount * refunded / BeforeDiscount.Amount, Currency).RoundToMinorUnits().Amount;
        }

        var refund = Math.Max(0, refunded - cancellationFee.Amount);
        return refund > Total.Amount ? Total.Amount : refund;
    }

    /// <summary>The parts of several items' prices added up (one currency): one refund formula for a desk cancellation of them all.</summary>
    public static ItemPrice Sum(IReadOnlyCollection<ItemPrice> prices) =>
        prices.Count == 0
            ? throw new ArgumentException("No prices to add up.", nameof(prices))
            : Of(prices.Select(p => p.Supplier).Aggregate((a, b) => a + b), prices.Select(p => p.Markup).Aggregate((a, b) => a + b),
                prices.Select(p => p.ServiceFee).Aggregate((a, b) => a + b)).WithDiscount(prices.Select(p => p.Discount).Aggregate((a, b) => a + b));

    /// <summary>For the staff timeline only (it names the net price and the markup): never shown to customers.</summary>
    public string Describe()
    {
        var rule = RuleId is { } id ? $"rule {id} v{RuleVersion}" : "no pricing rule";
        var discount = Discount.Amount > 0 ? string.Create(CultureInfo.InvariantCulture, $" - discount {Discount.Amount}") : string.Empty;
        return string.Create(CultureInfo.InvariantCulture,
            $"supplier {Supplier.Amount} + markup {Markup.Amount} + service fee {ServiceFee.Amount}{discount} = {Total.Amount} {Currency.Value} ({rule})");
    }
}
