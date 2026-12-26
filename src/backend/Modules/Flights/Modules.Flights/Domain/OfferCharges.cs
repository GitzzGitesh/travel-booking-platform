using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Flights.Domain;

/// <summary>
/// What we add to the supplier's price of an offer (ADR 0038): our markup and our service fee, as priced by the Pricing
/// module, and the rule that set them (none: both zero). The customer pays the supplier's price plus both. Markup is
/// Internal data: customers only ever see it folded into the fare, never on its own or as a net price.
/// </summary>
internal sealed class OfferCharges
{
    public OfferCharges(Money markup, Money serviceFee, IReadOnlyList<Money> perPersonMarkups, Guid? ruleId, int? ruleVersion)
    {
        ArgumentNullException.ThrowIfNull(perPersonMarkups);
        if (markup.Amount < 0 || serviceFee.Amount < 0 || markup.Currency != serviceFee.Currency
            || perPersonMarkups.Any(m => m.Amount < 0 || m.Currency != markup.Currency))
        {
            throw new ArgumentException("Charges are non-negative and in one currency.");
        }

        if (ruleId is null != ruleVersion is null)
        {
            throw new ArgumentException("A pricing rule is identified by its id and version together.", nameof(ruleVersion));
        }

        Markup = markup;
        ServiceFee = serviceFee;
        PerPersonMarkups = perPersonMarkups;
        RuleId = ruleId;
        RuleVersion = ruleVersion;
    }

    public Money Markup { get; }

    public Money ServiceFee { get; }

    /// <summary>
    /// With the supplier's per-passenger breakdown: the markup per passenger of each breakdown entry, in its order (shown
    /// folded into each passenger's base fare). Empty when the offer was priced without a breakdown.
    /// </summary>
    public IReadOnlyList<Money> PerPersonMarkups { get; }

    public Guid? RuleId { get; }

    public int? RuleVersion { get; }

    public CurrencyCode Currency => Markup.Currency;

    /// <summary>No rule applied (or none was stored yet): no markup and no fee.</summary>
    public static OfferCharges None(CurrencyCode currency) => new(new Money(0m, currency), new Money(0m, currency), [], null, null);

    /// <summary>The same amounts for the customer (the rule that set them may differ): what decides whether a price changed.</summary>
    public bool SameAmountsAs(OfferCharges other) => Markup == other.Markup && ServiceFee == other.ServiceFee;

    /// <summary>The customer's total for a supplier price these charges were priced on.</summary>
    public Money AddedTo(Money supplierPrice) => supplierPrice + Markup + ServiceFee;
}
