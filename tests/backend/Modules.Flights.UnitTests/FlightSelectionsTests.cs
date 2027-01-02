using Microsoft.Extensions.Time.Testing;
using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Infrastructure.ReferenceData;

namespace TravelBooking.Modules.Flights.UnitTests;

/// <summary>What Orders may see of a selection (Flights.Contracts): only Confirmed and unexpired is bookable.</summary>
public sealed class FlightSelectionsTests
{
    private readonly FakeTimeProvider _clock = new(SelectedOfferStateTests.Now);

    [Fact]
    public async Task A_confirmed_unexpired_selection_is_bookable_at_its_agreed_price_without_consent_fields()
    {
        var offer = SelectedOfferStateTests.NewSelection();
        offer.Revalidate(SelectedOfferStateTests.Current(270m), SelectedOfferStateTests.NoCharges, SelectedOfferStateTests.Now);

        var result = await Selections(offer).GetBookableAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken);

        result.Value.ShouldBe(new BookableFlightSelection(offer.Id, SelectedOfferStateTests.Selected, offer.OfferExpiresAt, null, null, offer.Adults, offer.Children, offer.Infants, offer.DocumentsRequired, offer.LastTravelDate) { SupplierPrice = SelectedOfferStateTests.Selected, Markup = new(0m, SelectedOfferStateTests.Selected.Currency), ServiceFee = new(0m, SelectedOfferStateTests.Selected.Currency) });
    }

    [Fact]
    public async Task An_accepted_price_change_is_bookable_with_its_consent_evidence()
    {
        var offer = SelectedOfferStateTests.NewSelection();
        offer.Revalidate(SelectedOfferStateTests.Current(310.5m), SelectedOfferStateTests.NoCharges, SelectedOfferStateTests.Now);
        var quote = offer.PriceQuoteId!.Value;
        offer.AcceptPrice(quote, SelectedOfferStateTests.Now.AddMinutes(1));

        var result = await Selections(offer).GetBookableAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken);

        result.Value.AgreedTotalPrice.ShouldBe(SelectedOfferStateTests.Xts(310.5m));
        result.Value.AcceptedPriceQuoteId.ShouldBe(quote);
        result.Value.PriceAcceptedAt.ShouldBe(SelectedOfferStateTests.Now.AddMinutes(1));
    }

    [Fact]
    public async Task F02_a_confirmed_selection_past_its_offer_expiry_is_expired()
    {
        var offer = SelectedOfferStateTests.NewSelection();
        offer.Revalidate(SelectedOfferStateTests.Current(270m), SelectedOfferStateTests.NoCharges, SelectedOfferStateTests.Now);
        _clock.Advance(TimeSpan.FromMinutes(30));

        var result = await Selections(offer).GetBookableAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken);

        result.Error.ShouldBe(FlightSelectionUnavailable.Expired);
    }

    [Fact]
    public async Task Unrevalidated_or_price_changed_selections_need_a_price_check()
    {
        var selected = SelectedOfferStateTests.NewSelection();
        var changed = SelectedOfferStateTests.NewSelection();
        changed.Revalidate(SelectedOfferStateTests.Current(310.5m), SelectedOfferStateTests.NoCharges, SelectedOfferStateTests.Now);

        (await Selections(selected).GetBookableAsync(selected.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken)).Error.ShouldBe(FlightSelectionUnavailable.NeedsPriceCheck);
        (await Selections(changed).GetBookableAsync(changed.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken)).Error.ShouldBe(FlightSelectionUnavailable.NeedsPriceCheck);
    }

    [Theory]
    [InlineData(SelectedOfferStatus.Expired, FlightSelectionUnavailable.Expired)]
    [InlineData(SelectedOfferStatus.SoldOut, FlightSelectionUnavailable.SoldOut)]
    internal async Task Unavailable_selections_are_reported(SelectedOfferStatus status, FlightSelectionUnavailable expected)
    {
        var offer = SelectedOfferStateTests.NewSelection();
        offer.MarkUnavailable(status);

        (await Selections(offer).GetBookableAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken)).Error.ShouldBe(expected);
    }

    [Fact]
    public async Task An_unknown_selection_is_not_found() =>
        (await Selections(SelectedOfferStateTests.NewSelection()).GetBookableAsync(Guid.NewGuid(), SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken))
            .Error.ShouldBe(FlightSelectionUnavailable.NotFound);

    [Fact]
    public async Task The_itinerary_carries_the_airline_name_from_the_directory()
    {
        var offer = SelectedOfferStateTests.NewSelection();
        var itineraries = new FlightItineraries(new SingleOfferStore(offer), new EmbeddedAirportDirectory(), new EmbeddedAirlineDirectory([new Airline("ZZ", "Zulu Air")]));

        var segment = (await itineraries.GetItineraryAsync(offer.Id, TestContext.Current.CancellationToken)).ShouldNotBeNull().Legs.Single().Segments.Single();

        segment.MarketingCarrier.ShouldBe("ZZ");
        segment.MarketingCarrierName.ShouldBe("Zulu Air");
    }

    [Fact]
    public async Task F135_an_airline_outside_the_directory_keeps_its_code_and_has_no_name()
    {
        var offer = SelectedOfferStateTests.NewSelection(); // ZZ is not in the embedded dataset
        var itineraries = new FlightItineraries(new SingleOfferStore(offer), new EmbeddedAirportDirectory(), new EmbeddedAirlineDirectory());

        var segment = (await itineraries.GetItineraryAsync(offer.Id, TestContext.Current.CancellationToken)).ShouldNotBeNull().Legs.Single().Segments.Single();

        segment.MarketingCarrier.ShouldBe("ZZ");
        segment.FlightNumber.ShouldBe("ZZ123");
        segment.MarketingCarrierName.ShouldBeNull();
    }

    // GetBookableAsync reads the store only: the revalidation handler is never called here.
    private FlightSelections Selections(SelectedOffer offer) =>
        new(new SingleOfferStore(offer), new RevalidateSelectedOfferHandler(new SingleOfferStore(offer), new FlightProviders([]), new FakeCustomerPricing(), BookingWindowTests.At(_clock), _clock), new FlightProviders([]), BookingWindowTests.At(_clock), _clock);

    private sealed class SingleOfferStore(SelectedOffer offer) : ISelectedOfferStore
    {
        public Task<SelectedOffer?> FindAsync(Guid searchId, Guid offerId, string? customerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> TryAddAsync(SelectedOffer offer, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<SelectedOffer>> FindByIdsAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SelectedOffer?> FindByIdAsync(Guid selectedOfferId, CancellationToken cancellationToken) =>
            Task.FromResult(selectedOfferId == offer.Id ? offer : null);

        public Task<SelectedOffer?> FindForUpdateAsync(Guid selectedOfferId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
