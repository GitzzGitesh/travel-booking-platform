using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Application;

/// <summary>
/// The Flights side of <see cref="IFlightSelections"/>: <see cref="GetBookableAsync"/> reads the stored selection only;
/// <see cref="RevalidateAsync"/> asks the supplier first.
/// </summary>
internal sealed class FlightSelections(ISelectedOfferStore store, RevalidateSelectedOfferHandler revalidation, FlightProviders providers, BookingWindow window, TimeProvider timeProvider) : IFlightSelections
{
    public async Task<Result<BookableFlightSelection, FlightSelectionUnavailable>> GetBookableAsync(Guid selectedOfferId, string customerId, CancellationToken cancellationToken) =>
        Bookable(Owned(await store.FindByIdAsync(selectedOfferId, cancellationToken), customerId));

    public async Task<Result<BookableFlightSelection, FlightSelectionUnavailable>> RevalidateAsync(Guid selectedOfferId, string customerId, CancellationToken cancellationToken)
    {
        if (Owned(await store.FindByIdAsync(selectedOfferId, cancellationToken), customerId) is not { } selected)
        {
            return Result<BookableFlightSelection, FlightSelectionUnavailable>.Failure(FlightSelectionUnavailable.NotFound);
        }

        // Checkout asks this right before payment: an offer its supplier cannot book and ticket (ADR 0036) is refused
        // before any money moves.
        if (providers.FindFor(selected.ProviderId, ProviderOperation.Book) is null
            || providers.FindFor(selected.ProviderId, ProviderOperation.RetrieveBooking) is null
            || providers.FindFor(selected.ProviderId, ProviderOperation.IssueTickets) is null)
        {
            return Result<BookableFlightSelection, FlightSelectionUnavailable>.Failure(FlightSelectionUnavailable.SupplierCannotBook);
        }

        var revalidated = await revalidation.HandleAsync(selectedOfferId, customerId, cancellationToken);
        if (revalidated.IsSuccess)
        {
            return Bookable(revalidated.Value);
        }

        return Result<BookableFlightSelection, FlightSelectionUnavailable>.Failure(revalidated.Error switch
        {
            SelectedOfferFailure.NotFound => FlightSelectionUnavailable.NotFound,
            SelectedOfferFailure.PriceChanged => FlightSelectionUnavailable.NeedsPriceCheck,
            SelectedOfferFailure.OfferExpired => FlightSelectionUnavailable.Expired,
            SelectedOfferFailure.SoldOut => FlightSelectionUnavailable.SoldOut,
            SelectedOfferFailure.CannotBeSold refused => For(refused.Reason),
            _ => FlightSelectionUnavailable.TryAgain, // Conflict or ProviderFailed: nothing changed
        });
    }

    // Only the selection's owner may order it: an anonymous selection, or another customer's, is simply not found.
    private static SelectedOffer? Owned(SelectedOffer? offer, string customerId) => offer is not null && offer.IsOwnedBy(customerId) ? offer : null;

    private static FlightSelectionUnavailable For(NotSellable reason) =>
        reason is NotSellable.DepartsTooSoon ? FlightSelectionUnavailable.DepartsTooSoon : FlightSelectionUnavailable.ReturnTooSoon;

    private Result<BookableFlightSelection, FlightSelectionUnavailable> Bookable(SelectedOffer? offer)
    {
        FlightSelectionUnavailable? unavailable = offer switch
        {
            null => FlightSelectionUnavailable.NotFound,
            { Status: SelectedOfferStatus.SoldOut } => FlightSelectionUnavailable.SoldOut,
            { Status: SelectedOfferStatus.Expired } => FlightSelectionUnavailable.Expired,
            _ when window.Check(offer.Slices) is { } notSellable => For(notSellable),
            { Status: not SelectedOfferStatus.Confirmed } => FlightSelectionUnavailable.NeedsPriceCheck,
            _ when offer.OfferExpiresAt <= timeProvider.GetUtcNow() => FlightSelectionUnavailable.Expired,
            _ => null,
        };

        return unavailable is { } reason
            ? Result<BookableFlightSelection, FlightSelectionUnavailable>.Failure(reason)
            : Result<BookableFlightSelection, FlightSelectionUnavailable>.Success(new BookableFlightSelection(
                offer!.Id, offer.CustomerAgreedTotal, offer.OfferExpiresAt, offer.AcceptedPriceQuoteId, offer.PriceAcceptedAt,
                offer.Adults, offer.Children, offer.Infants, offer.DocumentsRequired, offer.LastTravelDate)
            {
                SupplierPrice = offer.AgreedPrice,
                Markup = offer.Charges.Markup,
                ServiceFee = offer.Charges.ServiceFee,
                PricingRuleId = offer.Charges.RuleId,
                PricingRuleVersion = offer.Charges.RuleVersion,
            });
    }
}

/// <summary>
/// <see cref="IFlightItineraries"/>: the stored selection's flights and passenger mix (a read), with each airline's name
/// from the reference data (only the name crosses the boundary; an airline outside it has none).
/// </summary>
internal sealed class FlightItineraries(ISelectedOfferStore store, IAirportDirectory airports, IAirlineDirectory airlines) : IFlightItineraries
{
    public async Task<FlightItinerary?> GetItineraryAsync(Guid selectedOfferId, CancellationToken cancellationToken) =>
        await store.FindByIdAsync(selectedOfferId, cancellationToken) is { } offer ? Itinerary(offer) : null;

    public async Task<IReadOnlyDictionary<Guid, FlightItinerary>> GetItinerariesAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken) =>
        (await store.FindByIdsAsync(selectedOfferIds, cancellationToken)).ToDictionary(offer => offer.Id, Itinerary);

    private FlightItinerary Itinerary(SelectedOffer offer) => new(
        [.. offer.Slices.Select(slice => new FlightItineraryLeg([.. slice.Segments.Select(s => new FlightItinerarySegment(
            s.MarketingCarrier, s.FlightNumber, s.Origin.Value, s.Destination.Value, s.DepartureLocal, s.ArrivalLocal,
            airports.Find(s.Origin)?.TimeZoneId, airports.Find(s.Destination)?.TimeZoneId, airlines.Find(s.MarketingCarrier)?.Name))]))],
        offer.Cabin.ToString(), offer.Adults, offer.Children, offer.Infants)
    {
        Fare = Terms(offer),
    };

    private FlightFareTerms Terms(SelectedOffer offer)
    {
        var fare = offer.Fare;
        return new FlightFareTerms(
            fare.Family?.Name, fare.Baggage?.CheckedBags, fare.Baggage?.CheckedBagMaxWeightKg, fare.Baggage?.CabinBags, fare.Baggage?.CabinBagMaxWeightKg,
            fare.SeatSelection.ToString(), fare.Meal.ToString(), fare.Conditions.Refund.ToString(), fare.Conditions.Change.ToString(),
            [.. fare.Penalties.Select(p => new FlightFarePenalty(
                p.Kind.ToString(), p.Allowance.ToString(), p.Fee, p.UntilHoursBeforeDeparture, FarePenaltyDeadlines.UntilLocal(p, offer.Slices, airports)))]);
    }
}
