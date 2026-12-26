using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Pricing.Contracts;

public enum PricingProduct
{
    Flight,
    Hotel,
}

/// <summary>What a staff proposal does to the pricing rules (ADR 0038): the admin API's action names.</summary>
public enum PricingChangeAction
{
    Create,
    Update,
    Retire,
}

/// <summary>The flight cabin a rule may be scoped to (the same names as the flight search's cabin).</summary>
public enum PricingCabin
{
    Economy,
    PremiumEconomy,
    Business,
    First,
}

/// <summary>One entry of a flight's per-passenger breakdown: how many passengers pay this fare (base fare plus taxes, each).</summary>
public sealed record PricedPassengerFare
{
    public PricedPassengerFare(int count, Money perPersonFare)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(perPersonFare.Amount);
        Count = count;
        PerPersonFare = perPersonFare;
    }

    public int Count { get; }

    /// <summary>The supplier's fare per passenger of this entry: base fare plus taxes and fees.</summary>
    public Money PerPersonFare { get; }
}

/// <summary>
/// What to price: a supplier (net) total and what rules are matched on (ADR 0038). Build it with <see cref="ForFlight"/> or
/// <see cref="ForHotel"/>, which check that it is consistent.
/// </summary>
public sealed record PriceRequest
{
    private PriceRequest(PricingProduct product, Money supplierTotal, int passengers, string? origin, string? destination, PricingCabin? cabin,
        IReadOnlyList<PricedPassengerFare>? breakdown)
    {
        Product = product;
        SupplierTotal = supplierTotal;
        Passengers = passengers;
        Origin = origin;
        Destination = destination;
        Cabin = cabin;
        Breakdown = breakdown;
    }

    public PricingProduct Product { get; }

    /// <summary>The supplier's total, net of anything we add. For a hotel, the prepaid total only.</summary>
    public Money SupplierTotal { get; }

    /// <summary>Flights: every passenger, infants included. Hotels: 1 (fees are per stay).</summary>
    public int Passengers { get; }

    /// <summary>The outbound journey's first and last airport (IATA), for route rules; null for hotels.</summary>
    public string? Origin { get; }

    public string? Destination { get; }

    /// <summary>The searched cabin; null for hotels (and then only cabin-free rules match).</summary>
    public PricingCabin? Cabin { get; }

    /// <summary>The supplier's per-passenger breakdown when it states one (it must add up to the total); null otherwise.</summary>
    public IReadOnlyList<PricedPassengerFare>? Breakdown { get; }

    /// <param name="breakdown">Only a breakdown that adds up to <paramref name="supplierTotal"/>, with a count per entry summing to <paramref name="passengers"/>.</param>
    public static PriceRequest ForFlight(Money supplierTotal, int passengers, string origin, string destination, PricingCabin? cabin,
        IReadOnlyList<PricedPassengerFare>? breakdown)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(supplierTotal.Amount);
        ArgumentOutOfRangeException.ThrowIfLessThan(passengers, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        if (breakdown is not null
            && (breakdown.Count == 0
                || breakdown.Sum(p => p.Count) != passengers
                || breakdown.Any(p => p.PerPersonFare.Currency != supplierTotal.Currency)
                || breakdown.Sum(p => p.PerPersonFare.Amount * p.Count) != supplierTotal.Amount))
        {
            throw new ArgumentException("A breakdown covers every passenger, in the total's currency, and adds up to the total.", nameof(breakdown));
        }

        return new(PricingProduct.Flight, supplierTotal, passengers, origin, destination, cabin, breakdown);
    }

    /// <param name="prepaidTotal">What the customer pays us for the stay. Fees payable at the property are never passed: they are never marked up.</param>
    public static PriceRequest ForHotel(Money prepaidTotal)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(prepaidTotal.Amount);
        return new(PricingProduct.Hotel, prepaidTotal, 1, null, null, null, null);
    }
}

/// <summary>
/// What we add to a supplier total (ADR 0038): our markup and our service fee, each rounded once to the currency's minor
/// units, and the rule that set them (null when no rule applies: then both are zero). <see cref="CustomerTotal"/> is
/// exactly <see cref="SupplierTotal"/> + <see cref="Markup"/> + <see cref="ServiceFee"/>. Markup is Internal data: never
/// shown to customers on its own.
/// </summary>
/// <param name="PerPersonMarkups">With a breakdown: the markup per passenger of each breakdown entry, in the same order (their
/// sum times the counts is <see cref="Markup"/>). Empty without a breakdown.</param>
public sealed record PriceCharges(Money SupplierTotal, Money Markup, IReadOnlyList<Money> PerPersonMarkups, Money ServiceFee, Guid? RuleId, int? RuleVersion)
{
    public Money CustomerTotal => SupplierTotal + Markup + ServiceFee;
}

/// <summary>
/// The pricing rules could not be read: nothing can be priced right now. A <see cref="TryAgainException"/>, so the Api
/// answers 503 try-again. Never priced as zero instead (fail closed).
/// </summary>
public sealed class PricingUnavailableException(Exception innerException) : TryAgainException("The pricing rules could not be read.", innerException);

/// <summary>
/// Customer prices (ADR 0038): a read of the approved rules plus a pure computation, never a command. One read per call,
/// however many requests: price a whole search result at once.
/// </summary>
public interface ICustomerPricing
{
    /// <summary>
    /// The charges for each request, in the same order. One rule per request (the most specific of route and cabin, route,
    /// cabin, product default, in the request's currency); no rule in that currency means zero markup and zero fee (never
    /// converted). Fails closed: when the rules cannot be read it throws <see cref="PricingUnavailableException"/> (a
    /// <see cref="TryAgainException"/>: the Api answers 503); callers never fall back to zero charges.
    /// </summary>
    Task<IReadOnlyList<PriceCharges>> PriceAsync(IReadOnlyList<PriceRequest> requests, CancellationToken cancellationToken);
}
