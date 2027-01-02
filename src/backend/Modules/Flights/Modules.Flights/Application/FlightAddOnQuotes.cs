using System.Globalization;
using Microsoft.Extensions.Caching.Hybrid;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Application;

/// <summary>What the customer chose, by traveller (from zero: adults, then children, then infants) and flight.</summary>
internal sealed record AddOnChoices(
    IReadOnlyList<SeatChoice> Seats, IReadOnlyList<MealChoice> Meals, IReadOnlyList<BagChoice> Bags, bool Insurance);

internal sealed record SeatChoice(int Traveller, int Slice, int Segment, int Row, string Column);

internal sealed record MealChoice(int Traveller, int Slice, int Segment, string Code, int Quantity);

internal sealed record BagChoice(int Traveller, int Slice, string Code);

/// <summary>The choices priced by section, and their sum: the supplier's prices, never the client's.</summary>
internal sealed record AddOnQuote(Money Seats, Money Meals, Money Bags, Money Insurance)
{
    public Money Total => Seats + Meals + Bags + Insurance;
}

internal static class AddOnPricing
{
    /// <summary>The choices at the offered prices, or null when one of them is not offered to that traveller.</summary>
    public static AddOnQuote? Price(FlightAddOns offered, AddOnChoices choices, PassengerMix travellers, CurrencyCode currency)
    {
        var zero = new Money(0m, currency);
        var (seats, meals, bags) = (zero, zero, zero);

        // One seat per traveller on a flight, and one traveller per seat.
        if (choices.Seats.DistinctBy(s => (s.Traveller, s.Slice, s.Segment)).Count() != choices.Seats.Count
            || choices.Seats.DistinctBy(s => (s.Slice, s.Segment, s.Row, s.Column)).Count() != choices.Seats.Count
            || choices.Bags.DistinctBy(b => (b.Traveller, b.Slice)).Count() != choices.Bags.Count)
        {
            return null;
        }

        foreach (var choice in choices.Seats)
        {
            var seat = Flight(offered, choice.Slice, choice.Segment)?.SeatMap?.Rows.FirstOrDefault(r => r.Number == choice.Row)?
                .Seats.FirstOrDefault(s => s.Column == choice.Column);
            if (!IsSeated(choice.Traveller) || seat is not { Available: true, Price: { } price } || (seat.AdultsOnly && choice.Traveller >= travellers.Adults))
            {
                return null;
            }

            seats += price;
        }

        foreach (var perTraveller in choices.Meals.GroupBy(m => (m.Traveller, m.Slice, m.Segment)))
        {
            var flight = Flight(offered, perTraveller.Key.Slice, perTraveller.Key.Segment);
            if (!IsSeated(perTraveller.Key.Traveller) || flight is null || perTraveller.Any(m => m.Quantity < 1 || m.Quantity > flight.MealsPerTraveller)
                || perTraveller.Sum(m => m.Quantity) > flight.MealsPerTraveller)
            {
                return null;
            }

            foreach (var choice in perTraveller)
            {
                if (flight.Meals.FirstOrDefault(m => m.Code == choice.Code) is not { } meal)
                {
                    return null;
                }

                meals += new Money(meal.Price.Amount * choice.Quantity, meal.Price.Currency);
            }
        }

        foreach (var choice in choices.Bags)
        {
            var bag = offered.Bags.FirstOrDefault(b => b.Slice == choice.Slice)?.Options.FirstOrDefault(o => o.Code == choice.Code);
            if (!IsSeated(choice.Traveller) || bag is null)
            {
                return null;
            }

            bags += bag.Price;
        }

        if (choices.Insurance && offered.Insurance is null)
        {
            return null;
        }

        var insured = travellers.SeatedPassengers + travellers.Infants;
        var insurance = choices.Insurance ? new Money(offered.Insurance!.PricePerTraveller.Amount * insured, offered.Insurance.PricePerTraveller.Currency) : zero;
        return new AddOnQuote(seats, meals, bags, insurance);

        // An infant travels on an adult's lap: no seat, meal or bag of its own.
        bool IsSeated(int traveller) => traveller >= 0 && traveller < travellers.SeatedPassengers;
    }

    private static FlightSegmentAddOns? Flight(FlightAddOns offered, int slice, int segment) =>
        offered.Flights.FirstOrDefault(f => f.Slice == slice && f.Segment == segment);
}

/// <summary>Why the add-ons could not be priced: the selection or supplier failed, or (null) a choice is not offered.</summary>
internal sealed record AddOnQuoteFailure(SelectedOfferFailure? Selection);

/// <summary>
/// The add-ons of the customer's own selection (ADR 0061): reads only. Nothing is stored, ordered or charged yet. The
/// supplier's answer is kept for a few minutes, so that pricing each click does not call it again; a provider without
/// add-ons offers none, and the page then shows what the fare includes.
/// </summary>
internal sealed class FlightAddOnsHandler(ISelectedOfferStore store, FlightProviders providers, HybridCache cache, TimeProvider timeProvider)
{
    private static readonly HybridCacheEntryOptions _store = new() { Expiration = TimeSpan.FromMinutes(5), LocalCacheExpiration = TimeSpan.FromMinutes(5) };

    private static readonly HybridCacheEntryOptions _readOnly = new()
    {
        Flags = HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite,
    };

    /// <param name="customerId">The caller (from a validated token only), or null: another customer's selection is not found.</param>
    public async Task<Result<FlightAddOns, SelectedOfferFailure>> ListAsync(Guid selectedOfferId, string? customerId, CancellationToken cancellationToken)
    {
        var offer = await store.FindByIdAsync(selectedOfferId, cancellationToken);
        return offer is null || !offer.IsVisibleTo(customerId)
            ? Result<FlightAddOns, SelectedOfferFailure>.Failure(new SelectedOfferFailure.NotFound())
            : await OfferedAsync(offer, cancellationToken);
    }

    public async Task<Result<AddOnQuote, AddOnQuoteFailure>> QuoteAsync(
        Guid selectedOfferId, AddOnChoices choices, string? customerId, CancellationToken cancellationToken)
    {
        var offer = await store.FindByIdAsync(selectedOfferId, cancellationToken);
        if (offer is null || !offer.IsVisibleTo(customerId))
        {
            return Result<AddOnQuote, AddOnQuoteFailure>.Failure(new AddOnQuoteFailure(new SelectedOfferFailure.NotFound()));
        }

        var offered = await OfferedAsync(offer, cancellationToken);
        if (!offered.IsSuccess)
        {
            return Result<AddOnQuote, AddOnQuoteFailure>.Failure(new AddOnQuoteFailure(offered.Error));
        }

        var travellers = new PassengerMix(offer.Adults, offer.Children, offer.Infants);
        return AddOnPricing.Price(offered.Value, choices, travellers, offer.AgreedPrice.Currency) is { } quote
            ? Result<AddOnQuote, AddOnQuoteFailure>.Success(quote)
            : Result<AddOnQuote, AddOnQuoteFailure>.Failure(new AddOnQuoteFailure(null));
    }

    private async Task<Result<FlightAddOns, SelectedOfferFailure>> OfferedAsync(SelectedOffer offer, CancellationToken cancellationToken)
    {
        if (!offer.IsAvailable || offer.OfferExpiresAt <= timeProvider.GetUtcNow())
        {
            return Failure(offer.Status is SelectedOfferStatus.SoldOut ? new SelectedOfferFailure.SoldOut() : new SelectedOfferFailure.OfferExpired());
        }

        if (providers.FindFor(offer.ProviderId, ProviderOperation.ListAddOns) is not { } provider)
        {
            return Result<FlightAddOns, SelectedOfferFailure>.Success(FlightAddOns.None);
        }

        // A price check may give the offer a new reference, and then other add-ons.
        var key = string.Create(CultureInfo.InvariantCulture, $"flights:add-ons:{offer.Id:N}:{offer.RevalidatedAt?.UtcTicks ?? 0}");
        if (await cache.GetOrCreateAsync<FlightAddOns?>(key, static _ => ValueTask.FromResult<FlightAddOns?>(null), _readOnly, cancellationToken: cancellationToken) is { } known)
        {
            return Result<FlightAddOns, SelectedOfferFailure>.Success(known);
        }

        var result = await provider.ListAddOnsAsync(new ProviderOfferRef(offer.ProviderId, offer.ProviderOfferToken), cancellationToken);
        if (!result.IsSuccess)
        {
            return Failure(result.Error.Kind switch
            {
                ProviderErrorKind.OfferExpired => new SelectedOfferFailure.OfferExpired(),
                ProviderErrorKind.SoldOut => new SelectedOfferFailure.SoldOut(),
                _ => new SelectedOfferFailure.ProviderFailed(result.Error),
            });
        }

        await cache.SetAsync(key, result.Value, _store, cancellationToken: cancellationToken);
        return Result<FlightAddOns, SelectedOfferFailure>.Success(result.Value);
    }

    private static Result<FlightAddOns, SelectedOfferFailure> Failure(SelectedOfferFailure failure) =>
        Result<FlightAddOns, SelectedOfferFailure>.Failure(failure);
}
