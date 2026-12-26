using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Ports;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Flights.Application;

/// <summary>
/// Our charges on flight offers, from the Pricing module (ADR 0038): one call per search, selection or revalidation, with
/// the current approved rules. Fails closed: a <see cref="PricingUnavailableException"/> is never caught here, so nothing
/// is shown, selected or confirmed at a price without its charges (the Api answers 503 try-again).
/// </summary>
internal static class FlightPricing
{
    public static async Task<IReadOnlyList<OfferCharges>> PriceAsync(
        ICustomerPricing pricing, IReadOnlyList<FlightOffer> offers, int passengers, CabinClass cabin, CancellationToken cancellationToken)
    {
        if (offers.Count == 0)
        {
            return [];
        }

        var priced = await pricing.PriceAsync([.. offers.Select(offer => RequestFor(offer, passengers, cabin))], cancellationToken);
        if (priced.Count != offers.Count)
        {
            throw new InvalidOperationException("Pricing returned charges for a different number of offers.");
        }

        return [.. offers.Zip(priced, (offer, charges) => ToCharges(offer, charges))];
    }

    public static async Task<OfferCharges> PriceAsync(ICustomerPricing pricing, FlightOffer offer, int passengers, CabinClass cabin, CancellationToken cancellationToken) =>
        (await PriceAsync(pricing, [offer], passengers, cabin, cancellationToken))[0];

    /// <summary>
    /// Route rules match the outbound journey's first and last airport. The supplier's breakdown is passed only when it is
    /// consistent and counts every passenger (infants included); otherwise the markup is priced on the total.
    /// </summary>
    internal static PriceRequest RequestFor(FlightOffer offer, int passengers, CabinClass cabin)
    {
        var outbound = offer.Slices[0].Segments;
        var breakdown = offer.ConsistentFare.PriceBreakdown is { } stated && stated.Passengers.Sum(p => p.Count) == passengers
            ? stated.Passengers.Select(p => new PricedPassengerFare(p.Count, p.BaseFare + p.TaxesAndFees)).ToList()
            : null;
        return PriceRequest.ForFlight(offer.TotalPrice, passengers, outbound[0].Origin.Value, outbound[^1].Destination.Value, Cabin(cabin), breakdown);
    }

    private static OfferCharges ToCharges(FlightOffer offer, PriceCharges charges)
    {
        if (charges.SupplierTotal != offer.TotalPrice)
        {
            throw new InvalidOperationException("Pricing returned charges for another price.");
        }

        return new OfferCharges(charges.Markup, charges.ServiceFee, charges.PerPersonMarkups, charges.RuleId, charges.RuleVersion);
    }

    private static PricingCabin Cabin(CabinClass cabin) => cabin switch
    {
        CabinClass.Economy => PricingCabin.Economy,
        CabinClass.PremiumEconomy => PricingCabin.PremiumEconomy,
        CabinClass.Business => PricingCabin.Business,
        CabinClass.First => PricingCabin.First,
        _ => throw new ArgumentOutOfRangeException(nameof(cabin), cabin, "Undefined cabin class."),
    };
}
