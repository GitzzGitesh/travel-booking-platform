using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Hotels.Domain;

/// <summary>
/// What we add to the supplier's prepaid price of a stay (ADR 0038): our markup and our service fee, as priced by the
/// Pricing module, and the rule that set them (none: both zero). Fees payable at the property are never marked up. Markup
/// is Internal data: customers only ever see it folded into the room price.
/// </summary>
internal sealed record SelectionCharges
{
    public SelectionCharges(Money markup, Money serviceFee, Guid? ruleId, int? ruleVersion)
    {
        if (markup.Amount < 0 || serviceFee.Amount < 0 || markup.Currency != serviceFee.Currency)
        {
            throw new ArgumentException("Charges are non-negative and in one currency.");
        }

        if (ruleId is null != ruleVersion is null)
        {
            throw new ArgumentException("A pricing rule is identified by its id and version together.", nameof(ruleVersion));
        }

        Markup = markup;
        ServiceFee = serviceFee;
        RuleId = ruleId;
        RuleVersion = ruleVersion;
    }

    public Money Markup { get; }

    public Money ServiceFee { get; }

    public Guid? RuleId { get; }

    public int? RuleVersion { get; }

    public CurrencyCode Currency => Markup.Currency;

    /// <summary>No rule applied (or none was stored yet): no markup and no fee.</summary>
    public static SelectionCharges None(CurrencyCode currency) => new(new Money(0m, currency), new Money(0m, currency), null, null);

    /// <summary>The same amounts for the customer (the rule that set them may differ): what decides whether a price changed.</summary>
    public bool SameAmountsAs(SelectionCharges other) => Markup == other.Markup && ServiceFee == other.ServiceFee;

    /// <summary>The customer's total for a supplier price these charges were priced on.</summary>
    public Money AddedTo(Money supplierPrice) => supplierPrice + Markup + ServiceFee;
}
