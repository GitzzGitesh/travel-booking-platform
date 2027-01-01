using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Pricing.Contracts;

/// <summary>Why a promo code cannot be used for an order (ADR 0054): what a customer may be told.</summary>
public enum PromoRejection
{
    /// <summary>Unknown, not active, outside its dates, or fully used: one answer for all, so codes cannot be found by trying.</summary>
    Invalid,
    ProductNotCovered,
    CurrencyNotCovered,
    MinimumSpendNotMet,

    /// <summary>The discount would reach the whole price: an order is never free.</summary>
    CoversWholePrice,

    /// <summary>This customer already used the code as often as it allows.</summary>
    AlreadyUsed,
}

/// <param name="CustomerTotal">What the customer would pay without the code (server-side; never an amount payable at the property).</param>
/// <param name="OrderRevision">The order's revision as read by the caller: a removal event for an older revision never
/// releases a reservation made after it.</param>
public sealed record PromoReservationRequest(Guid OrderId, int OrderRevision, string CustomerId, string Code, PricingProduct Product, Money CustomerTotal);

/// <param name="Discount">Above zero, below the customer total, in its currency and minor units.</param>
public sealed record PromoReservation(Guid RedemptionId, string Code, Money Discount);

/// <param name="CustomerTotal">What the customer would pay without any code (server-side).</param>
public sealed record PromoOffersRequest(Guid OrderId, string CustomerId, PricingProduct Product, Money CustomerTotal);

/// <summary>A code the customer could apply to this order now.</summary>
/// <param name="Discount">What it would take off this order's total.</param>
/// <param name="Percent">For a percent discount; null for a fixed amount.</param>
public sealed record PromoOffer(string Code, Money Discount, decimal? Percent, DateTimeOffset ValidUntil);

/// <summary>
/// Promo codes at checkout (ADR 0054): a synchronous command under ADR 0015's conditions. Only Orders may call it: it
/// trusts the caller's ownership check and server-side total.
/// </summary>
public interface IPromoCodes
{
    /// <summary>
    /// Holds one use of the code for this order and returns the discount on the given total. Idempotent by order (at most one
    /// held use, enforced by the database): repeating it computes the discount again for the total now, and another code
    /// takes the place of the one held. A code already held for the order keeps its terms even if it was retired or ended
    /// meanwhile. A rejection changes nothing. The use is settled by Orders' events (redeemed or released). Fails closed:
    /// <see cref="PricingUnavailableException"/> when the codes cannot be read or keep changing (the Api answers 503).
    /// </summary>
    Task<Result<PromoReservation, PromoRejection>> ReserveAsync(PromoReservationRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// The codes staff chose to show customers that would work on this order now, the largest discount first (a read: nothing
    /// is held). A code that is not listed is never named here, so private codes stay private.
    /// </summary>
    Task<IReadOnlyList<PromoOffer>> ListOffersAsync(PromoOffersRequest request, CancellationToken cancellationToken);
}
