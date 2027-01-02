using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Ports;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Flights.Application;

/// <summary>Why a selected offer could not be revalidated, or its new price accepted.</summary>
internal abstract record SelectedOfferFailure
{
    private SelectedOfferFailure()
    {
    }

    internal sealed record NotFound : SelectedOfferFailure;

    /// <summary>F-01: the supplier's price differs from the agreed one; the offer holds the quote to show and accept.</summary>
    internal sealed record PriceChanged(SelectedOffer Offer) : SelectedOfferFailure;

    /// <summary>F-02: the offer expired. The customer searches again.</summary>
    internal sealed record OfferExpired : SelectedOfferFailure;

    /// <summary>F-03: the offer sold out. The customer searches again.</summary>
    internal sealed record SoldOut : SelectedOfferFailure;

    /// <summary>F-160, F-161: too close to departure, or to the outbound's arrival. Nothing changed; the customer chooses another flight.</summary>
    internal sealed record CannotBeSold(NotSellable Reason) : SelectedOfferFailure;

    /// <summary>The quote being accepted is not the current one (the price changed again, or nothing was quoted).</summary>
    internal sealed record StaleQuote : SelectedOfferFailure;

    /// <summary>Another request changed this selection at the same time; retrying is safe.</summary>
    internal sealed record Conflict : SelectedOfferFailure;

    /// <summary>The supplier could not answer (unavailable, throttled, or an unexpected error); nothing changed.</summary>
    internal sealed record ProviderFailed(ProviderError Error) : SelectedOfferFailure;
}

/// <summary>
/// Revalidates the customer's selected offer with the supplier before any booking step (booking rules: never trust a
/// stored or client price). The stored selection is the source: its opaque provider token is sent back verbatim.
/// Outcomes: Confirmed (same price), or a failure: PriceChanged (a saved quote the customer must accept, F-01), expired
/// (F-02, also decided locally once the offer's expiry has passed, without calling the supplier) or sold out (F-03).
/// Revalidation is a read at the supplier, so repeating it is safe. Our charges are priced again with the current rules
/// (ADR 0038): changed charges at the same supplier price are a quote too (F-05). Pricing fails closed: nothing is saved.
/// </summary>
internal sealed class RevalidateSelectedOfferHandler(ISelectedOfferStore store, FlightProviders providers, ICustomerPricing pricing, BookingWindow window, TimeProvider timeProvider)
{
    /// <param name="customerId">The caller (from a validated token only), or null: another customer's selection is not found.</param>
    public async Task<Result<SelectedOffer, SelectedOfferFailure>> HandleAsync(Guid selectedOfferId, string? customerId, CancellationToken cancellationToken)
    {
        var offer = await store.FindForUpdateAsync(selectedOfferId, cancellationToken);
        if (offer is null || !offer.IsVisibleTo(customerId))
        {
            return Failure(new SelectedOfferFailure.NotFound());
        }

        if (Unavailable(offer) is { } unavailable)
        {
            return Failure(unavailable);
        }

        var now = timeProvider.GetUtcNow();
        if (offer.OfferExpiresAt <= now)
        {
            return await MarkUnavailable(offer, SelectedOfferStatus.Expired, cancellationToken);
        }

        if (window.Check(offer.Slices) is { } notSellable)
        {
            return Failure(new SelectedOfferFailure.CannotBeSold(notSellable));
        }

        if (providers.FindFor(offer.ProviderId, ProviderOperation.Revalidate) is not { } provider)
        {
            // Its provider is not configured here, or its adapter cannot revalidate (for now): not terminal, as
            // configuration can change back. It is never sent to another provider.
            return Failure(new SelectedOfferFailure.ProviderFailed(new ProviderError(ProviderErrorKind.Unavailable, "The offer's provider is not configured.")));
        }

        var revalidated = await provider.RevalidateAsync(new ProviderOfferRef(offer.ProviderId, offer.ProviderOfferToken), cancellationToken);
        if (!revalidated.IsSuccess)
        {
            return revalidated.Error.Kind switch
            {
                ProviderErrorKind.OfferExpired => await MarkUnavailable(offer, SelectedOfferStatus.Expired, cancellationToken),
                ProviderErrorKind.SoldOut => await MarkUnavailable(offer, SelectedOfferStatus.SoldOut, cancellationToken),
                _ => Failure(new SelectedOfferFailure.ProviderFailed(revalidated.Error)),
            };
        }

        if (revalidated.Value.ExpiresAt <= now)
        {
            return await MarkUnavailable(offer, SelectedOfferStatus.Expired, cancellationToken);
        }

        // The supplier may have moved the flights since they were selected.
        if (window.Check(revalidated.Value.Slices) is { } moved)
        {
            return Failure(new SelectedOfferFailure.CannotBeSold(moved));
        }

        var charges = await FlightPricing.PriceAsync(pricing, revalidated.Value, offer.Adults + offer.Children + offer.Infants, offer.Cabin, cancellationToken);
        offer.Revalidate(revalidated.Value, charges, now);
        if (!await store.TrySaveAsync(cancellationToken))
        {
            return Failure(new SelectedOfferFailure.Conflict());
        }

        // The quote is saved, but the offer cannot proceed until the customer accepts it (F-01).
        return offer.Status is SelectedOfferStatus.PriceChanged
            ? Failure(new SelectedOfferFailure.PriceChanged(offer))
            : Result<SelectedOffer, SelectedOfferFailure>.Success(offer);
    }

    internal static SelectedOfferFailure? Unavailable(SelectedOffer offer) => offer.Status switch
    {
        SelectedOfferStatus.Expired => new SelectedOfferFailure.OfferExpired(),
        SelectedOfferStatus.SoldOut => new SelectedOfferFailure.SoldOut(),
        _ => null,
    };

    private async Task<Result<SelectedOffer, SelectedOfferFailure>> MarkUnavailable(
        SelectedOffer offer, SelectedOfferStatus reason, CancellationToken cancellationToken)
    {
        offer.MarkUnavailable(reason);
        if (!await store.TrySaveAsync(cancellationToken))
        {
            return Failure(new SelectedOfferFailure.Conflict());
        }

        return Failure(Unavailable(offer)!);
    }

    private static Result<SelectedOffer, SelectedOfferFailure> Failure(SelectedOfferFailure failure) =>
        Result<SelectedOffer, SelectedOfferFailure>.Failure(failure);
}

/// <summary>
/// The customer accepts a changed price (F-01) by the quote id they were shown. Idempotent: accepting the same quote
/// again returns the confirmed selection. The price itself never comes from the client.
/// </summary>
internal sealed class AcceptSelectedOfferPriceHandler(ISelectedOfferStore store, BookingWindow window, TimeProvider timeProvider)
{
    /// <param name="customerId">The caller (from a validated token only), or null: only the owner accepts an owned selection's price.</param>
    public async Task<Result<SelectedOffer, SelectedOfferFailure>> HandleAsync(Guid selectedOfferId, Guid priceQuoteId, string? customerId, CancellationToken cancellationToken)
    {
        var offer = await store.FindForUpdateAsync(selectedOfferId, cancellationToken);
        if (offer is null || !offer.IsVisibleTo(customerId))
        {
            return Result<SelectedOffer, SelectedOfferFailure>.Failure(new SelectedOfferFailure.NotFound());
        }

        if (offer.IsAvailable && window.Check(offer.Slices) is { } notSellable)
        {
            return Result<SelectedOffer, SelectedOfferFailure>.Failure(new SelectedOfferFailure.CannotBeSold(notSellable));
        }

        var accepted = offer.AcceptPrice(priceQuoteId, timeProvider.GetUtcNow());

        // Acceptance changes the row, and so may an expiry found while accepting: both are saved.
        if (!await store.TrySaveAsync(cancellationToken))
        {
            return Result<SelectedOffer, SelectedOfferFailure>.Failure(new SelectedOfferFailure.Conflict());
        }

        return accepted.IsSuccess
            ? Result<SelectedOffer, SelectedOfferFailure>.Success(offer)
            : Result<SelectedOffer, SelectedOfferFailure>.Failure(accepted.Error switch
            {
                AcceptPriceFailure.OfferExpired => new SelectedOfferFailure.OfferExpired(),
                AcceptPriceFailure.SoldOut => new SelectedOfferFailure.SoldOut(),
                _ => new SelectedOfferFailure.StaleQuote(),
            });
    }
}
