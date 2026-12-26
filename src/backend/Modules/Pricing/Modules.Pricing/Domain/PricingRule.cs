using System.Globalization;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Pricing.Domain;

internal enum PricingError
{
    /// <summary>A scope or terms outside the rules (negative, out of range, too many decimals, a flight-only part on a hotel).</summary>
    InvalidTerms,

    /// <summary>Already approved, rejected, withdrawn or expired: nothing changes.</summary>
    AlreadyDecided,

    /// <summary>Maker-checker: nobody approves or rejects their own proposal.</summary>
    SelfApproval,

    /// <summary>Pending longer than the approval window: propose again.</summary>
    Expired,

    /// <summary>Only the requester withdraws a proposal.</summary>
    WithdrawalOnly,

    /// <summary>The scope already has an active rule: propose an update instead.</summary>
    RuleExists,

    /// <summary>The rule changed (or was retired) since the proposal was made: propose again from the current version.</summary>
    StaleProposal,
}

/// <summary>
/// Where a rule applies (ADR 0038): a product and a currency (rules are never converted), and for flights optionally a
/// route (both airports, outbound direction only) and a cabin. Hotel rules have neither.
/// </summary>
internal sealed record PricingRuleScope(PricingProduct Product, CurrencyCode Currency, string? Origin, string? Destination, PricingCabin? Cabin)
{
    public static Result<PricingRuleScope, PricingError> Create(PricingProduct product, string? currency, string? origin, string? destination, PricingCabin? cabin)
    {
        var valid = Enum.IsDefined(product) && CurrencyCode.IsValid(currency)
            && (cabin is null || Enum.IsDefined(cabin.Value))
            && (origin is null) == (destination is null)
            && (origin is null || (IsAirport(origin) && IsAirport(destination) && !string.Equals(origin, destination, StringComparison.Ordinal)))
            && (product is PricingProduct.Flight || (origin is null && cabin is null));
        return valid
            ? Result<PricingRuleScope, PricingError>.Success(new(product, new CurrencyCode(currency!), origin, destination, cabin))
            : Result<PricingRuleScope, PricingError>.Failure(PricingError.InvalidTerms);
    }

    /// <summary>route and cabin (3) &gt; route (2) &gt; cabin (1) &gt; the product default (0).</summary>
    public int Specificity => (Origin is null ? 0 : 2) + (Cabin is null ? 0 : 1);

    public bool Matches(PriceRequest request) =>
        request.Product == Product
        && request.SupplierTotal.Currency == Currency
        && (Origin is null || (string.Equals(request.Origin, Origin, StringComparison.Ordinal) && string.Equals(request.Destination, Destination, StringComparison.Ordinal)))
        && (Cabin is null || request.Cabin == Cabin);

    public override string ToString() =>
        $"{Product} {Currency}{(Origin is null ? string.Empty : $" {Origin}-{Destination}")}{(Cabin is null ? string.Empty : $" {Cabin}")}";

    private static bool IsAirport(string? code) => code is { Length: 3 } && code.All(char.IsAsciiLetterUpper);
}

/// <summary>
/// What a rule adds (ADR 0038): a markup (a percentage of the supplier fare, 0 to 100 with at most 2 decimals, plus a fixed
/// amount per passenger for flights or per stay for hotels) and a service fee (per booking, plus per passenger for flights
/// only). Fixed amounts are 0 to <see cref="MaxFixedAmount"/>, in the currency's minor units. No negative values: discounts
/// are promotions (Q17), not rules.
/// </summary>
internal sealed record PricingRuleTerms(decimal MarkupPercent, decimal MarkupFixed, decimal ServiceFeePerBooking, decimal ServiceFeePerPassenger)
{
    public const decimal MaxFixedAmount = 10000m;

    public static Result<PricingRuleTerms, PricingError> Create(
        PricingRuleScope scope, decimal markupPercent, decimal markupFixed, decimal serviceFeePerBooking, decimal serviceFeePerPassenger)
    {
        bool IsFixed(decimal amount) => amount is >= 0 and <= MaxFixedAmount && new Money(amount, scope.Currency).IsInMinorUnits();

        var valid = markupPercent is >= 0 and <= 100 && Math.Round(markupPercent, 2) == markupPercent
            && IsFixed(markupFixed) && IsFixed(serviceFeePerBooking) && IsFixed(serviceFeePerPassenger)
            && (scope.Product is PricingProduct.Flight || serviceFeePerPassenger == 0);
        return valid
            ? Result<PricingRuleTerms, PricingError>.Success(new(markupPercent, markupFixed, serviceFeePerBooking, serviceFeePerPassenger))
            : Result<PricingRuleTerms, PricingError>.Failure(PricingError.InvalidTerms);
    }

    /// <summary>A short audit summary: amounts only (without trailing zeros, whatever scale they were stored with), never personal data.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"markup {Plain(MarkupPercent)}% + {Plain(MarkupFixed)}; fee {Plain(ServiceFeePerBooking)} per booking + {Plain(ServiceFeePerPassenger)} per passenger");

    // Dividing by 1 at scale 28 drops trailing zeros (10.0000 prints as 10).
    private static decimal Plain(decimal value) => value / 1.0000000000000000000000000000m;
}

/// <summary>
/// An approved pricing rule (ADR 0038). It changes only through an approved <see cref="PricingChange"/>: created, updated
/// (its <see cref="Version"/> + 1) or retired. One active rule per scope (a unique index), so matching never ties.
/// </summary>
internal sealed class PricingRule
{
    private PricingRule()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>1 when created, + 1 for every approved update: a proposal names the version it was made from.</summary>
    public int Version { get; private set; }

    public PricingProduct Product { get; private set; }

    public string CurrencyCode { get; private set; } = string.Empty;

    public string? Origin { get; private set; }

    public string? Destination { get; private set; }

    public PricingCabin? Cabin { get; private set; }

    public decimal MarkupPercent { get; private set; }

    public decimal MarkupFixed { get; private set; }

    public decimal ServiceFeePerBooking { get; private set; }

    public decimal ServiceFeePerPassenger { get; private set; }

    public DateTimeOffset ActiveSince { get; private set; }

    public DateTimeOffset? RetiredAt { get; private set; }

    /// <summary>The approved change that last created, updated or retired the rule.</summary>
    public Guid LastChangeId { get; private set; }

    public bool IsActive => RetiredAt is null;

    public PricingRuleScope Scope => new(Product, new CurrencyCode(CurrencyCode), Origin, Destination, Cabin);

    public PricingRuleTerms Terms => new(MarkupPercent, MarkupFixed, ServiceFeePerBooking, ServiceFeePerPassenger);

    public static PricingRule Create(PricingRuleScope scope, PricingRuleTerms terms, Guid changeId, DateTimeOffset at)
    {
        var rule = new PricingRule
        {
            Id = Guid.NewGuid(),
            Version = 1,
            Product = scope.Product,
            CurrencyCode = scope.Currency.Value,
            Origin = scope.Origin,
            Destination = scope.Destination,
            Cabin = scope.Cabin,
            ActiveSince = at,
            LastChangeId = changeId,
        };
        rule.SetTerms(terms);
        return rule;
    }

    public void Update(PricingRuleTerms terms, Guid changeId)
    {
        SetTerms(terms);
        Version++;
        LastChangeId = changeId;
    }

    public void Retire(Guid changeId, DateTimeOffset at)
    {
        RetiredAt = at;
        LastChangeId = changeId;
    }

    private void SetTerms(PricingRuleTerms terms)
    {
        MarkupPercent = terms.MarkupPercent;
        MarkupFixed = terms.MarkupFixed;
        ServiceFeePerBooking = terms.ServiceFeePerBooking;
        ServiceFeePerPassenger = terms.ServiceFeePerPassenger;
    }
}
