using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Endpoints;
using TravelBooking.Modules.Flights.Infrastructure;
using TravelBooking.Modules.Flights.Ports;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Flights.UnitTests;

/// <summary>
/// Our markup and service fee on flight offers (ADR 0038): priced at search, selection and revalidation with the current
/// rules, compared at revalidation like the supplier's price (F-05), adopted with an accepted quote, failing closed (F-06),
/// and never shown to customers as a net price or a markup.
/// </summary>
public sealed class OfferPricingTests
{
    private static readonly DateTimeOffset _now = SelectedOfferStateTests.Now;
    private static readonly Guid _rule = FakeCustomerPricing.RuleId;

    // --- The selection's state machine with charges ---

    [Fact]
    public void A_selection_keeps_its_charges_and_its_customer_total()
    {
        var offer = Selection(Charges(markup: 20m, fee: 5m));

        offer.AgreedPrice.ShouldBe(Xts(270m)); // the supplier's
        offer.CustomerAgreedTotal.ShouldBe(Xts(295m));
        offer.CustomerSelectedTotal.ShouldBe(Xts(295m));
        (offer.Charges.Markup, offer.Charges.ServiceFee, offer.Charges.RuleId, offer.Charges.RuleVersion).ShouldBe((Xts(20m), Xts(5m), _rule, 1));
    }

    [Fact]
    public void The_same_price_and_the_same_charges_confirm_and_keep_the_agreed_rule()
    {
        var offer = Selection(Charges(markup: 20m, fee: 5m));

        offer.Revalidate(SelectedOfferStateTests.Current(270m), Charges(markup: 20m, fee: 5m, version: 2), _now);

        offer.Status.ShouldBe(SelectedOfferStatus.Confirmed);
        offer.CustomerAgreedTotal.ShouldBe(Xts(295m));
        offer.Charges.RuleVersion.ShouldBe(1); // the amounts agreed are unchanged, and so is what set them
    }

    [Fact]
    public void A_confirmed_breakdown_in_another_order_keeps_each_passengers_own_markup()
    {
        var offer = SelectedOffer.Select(Guid.NewGuid(), Guid.NewGuid(), SelectedOfferStateTests.Criteria(), BreakdownOffer(),
            new OfferCharges(Xts(25m), Xts(4m), [Xts(10m), Xts(5m)], _rule, 1), _now.AddMinutes(-5), SelectedOfferStateTests.Customer);
        var reordered = SelectedOfferStateTests.Current(270m) with
        {
            Fare = new FlightFare
            {
                PriceBreakdown = new FlightPriceBreakdown([
                    new PassengerFare(PassengerType.Infant, 1, Xts(20m), Xts(10m)),
                    new PassengerFare(PassengerType.Adult, 2, Xts(100m), Xts(20m))]),
            },
        };

        offer.Revalidate(reordered, new OfferCharges(Xts(25m), Xts(4m), [Xts(5m), Xts(10m)], _rule, 2), _now); // the same total, priced in the new order

        offer.Status.ShouldBe(SelectedOfferStatus.Confirmed);
        offer.Charges.RuleVersion.ShouldBe(1);
        FlightPriceBreakdownResponse.From(offer.Fare.PriceBreakdown!, offer.Charges)!.Passengers.Select(p => (p.Type, p.BaseFare.Amount)).ShouldBe(
            [(PassengerType.Infant, "25"), (PassengerType.Adult, "110")]);
    }

    [Theory]
    [InlineData(20, 7)] // a fee change
    [InlineData(25, 5)] // a markup change
    [InlineData(0, 0)] // a rule retired: lower is a change too, never applied silently
    public void F05_other_charges_at_the_same_supplier_price_are_a_quote(double markup, double fee)
    {
        var offer = Selection(Charges(markup: 20m, fee: 5m));
        var changed = Charges((decimal)markup, (decimal)fee, version: 2);

        offer.Revalidate(SelectedOfferStateTests.Current(270m), changed, _now);

        offer.Status.ShouldBe(SelectedOfferStatus.PriceChanged);
        offer.QuotedPrice.ShouldBe(Xts(270m));
        offer.CustomerQuotedTotal.ShouldBe(Xts(270m + (decimal)markup + (decimal)fee));
        offer.QuotedCharges!.ServiceFee.ShouldBe(Xts((decimal)fee));
        offer.CustomerAgreedTotal.ShouldBe(Xts(295m)); // unchanged until accepted
        offer.PriceQuoteId.ShouldNotBeNull();
    }

    [Fact]
    public void The_same_changed_quote_keeps_its_id_and_changed_charges_on_it_make_a_new_one()
    {
        var offer = Selection(Charges(markup: 20m, fee: 5m));
        offer.Revalidate(SelectedOfferStateTests.Current(270m), Charges(markup: 20m, fee: 7m), _now);
        var quote = offer.PriceQuoteId;

        offer.Revalidate(SelectedOfferStateTests.Current(270m), Charges(markup: 20m, fee: 7m), _now);
        offer.PriceQuoteId.ShouldBe(quote);

        offer.Revalidate(SelectedOfferStateTests.Current(270m), Charges(markup: 20m, fee: 9m), _now);
        offer.PriceQuoteId.ShouldNotBe(quote);
        offer.AcceptPrice(quote!.Value, _now).Error.ShouldBe(AcceptPriceFailure.StaleQuote);
    }

    [Fact]
    public void Accepting_a_quote_adopts_its_price_and_its_charges_together()
    {
        var offer = Selection(Charges(markup: 20m, fee: 5m));
        offer.Revalidate(SelectedOfferStateTests.Current(300m), Charges(markup: 22m, fee: 7m, version: 2), _now);

        offer.AcceptPrice(offer.PriceQuoteId!.Value, _now).IsSuccess.ShouldBeTrue();

        offer.AgreedPrice.ShouldBe(Xts(300m));
        (offer.Charges.Markup, offer.Charges.ServiceFee, offer.Charges.RuleVersion).ShouldBe((Xts(22m), Xts(7m), 2));
        offer.CustomerAgreedTotal.ShouldBe(Xts(329m));
        offer.CustomerSelectedTotal.ShouldBe(Xts(295m)); // what was selected, kept for comparison
        offer.QuotedCharges.ShouldBeNull();
        offer.CustomerQuotedTotal.ShouldBeNull();

        // Revalidated again at the accepted price and charges: confirmed.
        offer.Revalidate(SelectedOfferStateTests.Current(300m), Charges(markup: 22m, fee: 7m, version: 2), _now);
        offer.Status.ShouldBe(SelectedOfferStatus.Confirmed);
    }

    [Fact]
    public void An_unavailable_offer_drops_its_quoted_charges()
    {
        var offer = Selection(Charges(markup: 20m, fee: 5m));
        offer.Revalidate(SelectedOfferStateTests.Current(270m), Charges(markup: 20m, fee: 9m), _now);

        offer.MarkUnavailable(SelectedOfferStatus.SoldOut);

        offer.QuotedCharges.ShouldBeNull();
        offer.CustomerQuotedTotal.ShouldBeNull();
    }

    [Fact]
    public void Charges_in_another_currency_than_the_price_are_refused_never_converted()
    {
        Should.Throw<ArgumentException>(() => SelectedOffer.Select(
            Guid.NewGuid(), Guid.NewGuid(), SelectedOfferStateTests.Criteria(), SelectedOfferStateTests.Current(270m), OfferCharges.None(new CurrencyCode("EUR")), _now.AddMinutes(-5)));
        Should.Throw<ArgumentException>(() => Selection(Charges(20m, 5m)).Revalidate(SelectedOfferStateTests.Current(270m), OfferCharges.None(new CurrencyCode("EUR")), _now));
    }

    [Fact]
    public void Charges_are_non_negative_in_one_currency_with_a_whole_rule_reference()
    {
        Should.Throw<ArgumentException>(() => new OfferCharges(Xts(-1m), Xts(0m), [], null, null));
        Should.Throw<ArgumentException>(() => new OfferCharges(Xts(0m), new Money(1m, new CurrencyCode("EUR")), [], null, null));
        Should.Throw<ArgumentException>(() => new OfferCharges(Xts(0m), Xts(0m), [Xts(-1m)], null, null));
        Should.Throw<ArgumentException>(() => new OfferCharges(Xts(1m), Xts(0m), [], _rule, null));
    }

    // --- Handlers ---

    [Fact]
    public async Task Search_totals_include_the_charges_priced_in_one_call_with_the_route_cabin_and_every_passenger()
    {
        var pricing = new FakeCustomerPricing { MarkupPerPassenger = 10m, ServiceFee = 4m };
        var criteria = new FlightSearchCriteria(new AirportCode("LHR"), new AirportCode("JFK"), new DateOnly(2027, 3, 20), null, new PassengerMix(2, 0, 1), CabinClass.Business);
        var offers = new[] { BreakdownOffer(), SelectedOfferStateTests.Current(500m) };

        var result = await SearchHandler(offers, pricing).HandleAsync(criteria, TestContext.Current.CancellationToken);

        pricing.Calls.ShouldBe(1);
        var request = pricing.Requests[0];
        (request.Product, request.Passengers, request.Origin, request.Destination, request.Cabin).ShouldBe((PricingProduct.Flight, 3, "LHR", "JFK", PricingCabin.Business));
        request.Breakdown!.Select(p => (p.Count, p.PerPersonFare)).ShouldBe([(2, Xts(120m)), (1, Xts(30m))]);
        pricing.Requests[1].Breakdown.ShouldBeNull(); // no breakdown stated: markup on the total

        var response = FlightSearchResponse.From(result.Value, new Infrastructure.ReferenceData.EmbeddedAirportDirectory(), new Infrastructure.ReferenceData.EmbeddedAirlineDirectory());
        var first = response.Offers[0];
        (first.TotalPrice, first.ServiceFee).ShouldBe((new MoneyResponse("304", "XTS"), new MoneyResponse("4", "XTS"))); // 270 + 3 x 10 + 4
        response.Offers[1].TotalPrice.ShouldBe(new MoneyResponse("534", "XTS"));
    }

    [Fact]
    public void A_breakdown_that_does_not_count_every_passenger_is_not_passed_to_pricing()
    {
        // The supplier prices 1 adult; the search has 2 passengers.
        var request = FlightPricing.RequestFor(SelectedOfferStateTests.Current(270m) with { Fare = new FlightFare { PriceBreakdown = Breakdown(adults: 1) } }, 2, CabinClass.Economy);

        request.Breakdown.ShouldBeNull();
        request.Passengers.ShouldBe(2);
    }

    [Fact]
    public async Task F06_a_search_fails_closed_when_the_pricing_rules_cannot_be_read()
    {
        var pricing = new FakeCustomerPricing { Unavailable = true };

        await Should.ThrowAsync<PricingUnavailableException>(() =>
            SearchHandler([SelectedOfferStateTests.Current(270m)], pricing).HandleAsync(SearchCriteria(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_selection_is_priced_now_with_the_current_rules()
    {
        var (cache, searchId, offerId) = await CachedSearch(SelectedOfferStateTests.Current(270m));
        var store = new RecordingStore();
        var pricing = new FakeCustomerPricing { MarkupPerPassenger = 15m, ServiceFee = 3m };

        var result = await new SelectFlightOfferHandler(cache, store, pricing, BookingWindowTests.At(new FakeTimeProvider(_now)), new FakeTimeProvider(_now)).HandleAsync(searchId, offerId, "customer-1", TestContext.Current.CancellationToken);

        result.Value.Offer.CustomerAgreedTotal.ShouldBe(Xts(288m));
        store.Added.ShouldHaveSingleItem().Charges.RuleId.ShouldBe(_rule);
    }

    [Fact]
    public async Task F06_a_selection_fails_closed_and_stores_nothing_when_the_pricing_rules_cannot_be_read()
    {
        var (cache, searchId, offerId) = await CachedSearch(SelectedOfferStateTests.Current(270m));
        var store = new RecordingStore();

        await Should.ThrowAsync<PricingUnavailableException>(() =>
            new SelectFlightOfferHandler(cache, store, new FakeCustomerPricing { Unavailable = true }, BookingWindowTests.At(new FakeTimeProvider(_now)), new FakeTimeProvider(_now))
                .HandleAsync(searchId, offerId, "customer-1", TestContext.Current.CancellationToken));
        store.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task F05_a_rule_approved_after_selection_makes_the_revalidation_a_quote()
    {
        var offer = Selection(OfferCharges.None(Xts(0m).Currency));
        var store = new RecordingStore(offer);
        var pricing = new FakeCustomerPricing { MarkupPerPassenger = 10m, ServiceFee = 5m };

        var result = await Revalidation(store, pricing).HandleAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken);

        result.Error.ShouldBeOfType<SelectedOfferFailure.PriceChanged>();
        (offer.CustomerAgreedTotal, offer.CustomerQuotedTotal).ShouldBe((Xts(270m), Xts(285m)));
        store.Saves.ShouldBe(1);
    }

    [Fact]
    public async Task F06_a_revalidation_fails_closed_and_saves_nothing_when_the_pricing_rules_cannot_be_read()
    {
        var offer = Selection(Charges(20m, 5m));
        var store = new RecordingStore(offer);

        await Should.ThrowAsync<PricingUnavailableException>(() =>
            Revalidation(store, new FakeCustomerPricing { Unavailable = true }).HandleAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken));

        offer.Status.ShouldBe(SelectedOfferStatus.Selected);
        store.Saves.ShouldBe(0);
    }

    [Fact]
    public async Task A_bookable_selection_carries_the_customer_total_and_its_composition()
    {
        var offer = Selection(Charges(20m, 5m));
        var store = new RecordingStore(offer);
        var pricing = new FakeCustomerPricing { MarkupPerPassenger = 20m, ServiceFee = 5m };
        var revalidation = Revalidation(store, pricing);
        var providers = new FlightProviders([new RevalidatingProvider()]);

        var result = await new FlightSelections(store, revalidation, providers, BookingWindowTests.At(new FakeTimeProvider(_now)), new FakeTimeProvider(_now)).RevalidateAsync(offer.Id, SelectedOfferStateTests.Customer, TestContext.Current.CancellationToken);

        var bookable = result.Value;
        (bookable.AgreedTotalPrice, bookable.SupplierPrice, bookable.Markup, bookable.ServiceFee).ShouldBe((Xts(295m), Xts(270m), Xts(20m), Xts(5m)));
        (bookable.PricingRuleId, bookable.PricingRuleVersion).ShouldBe((_rule, 1));
    }

    // --- What customers see ---

    [Fact]
    public void The_customer_breakdown_folds_the_markup_into_each_base_fare_and_adds_up_to_the_total_less_the_fee()
    {
        var charges = new OfferCharges(Xts(25m), Xts(4m), [Xts(10m), Xts(5m)], _rule, 1);

        var breakdown = FlightPriceBreakdownResponse.From(Breakdown(adults: 2, infants: 1), charges)!;

        breakdown.Passengers.Select(p => (p.Type, p.BaseFare.Amount, p.TaxesAndFees.Amount)).ShouldBe(
            [(PassengerType.Adult, "110", "20"), (PassengerType.Infant, "25", "10")]);
        (breakdown.BaseFare.Amount, breakdown.TaxesAndFees.Amount).ShouldBe(("245", "50")); // 270 supplier + 25 markup = 295 = 299 - 4
    }

    [Fact]
    public void A_markup_priced_on_the_total_is_never_shown_as_a_breakdown_that_does_not_add_up()
    {
        var charges = new OfferCharges(Xts(25m), Xts(4m), [], _rule, 1);

        FlightPriceBreakdownResponse.From(Breakdown(adults: 2, infants: 1), charges).ShouldBeNull();
        FlightPriceBreakdownResponse.From(Breakdown(adults: 2, infants: 1), OfferCharges.None(Xts(0m).Currency)).ShouldNotBeNull();
    }

    [Fact]
    public void The_price_changed_problem_shows_customer_totals_and_fees_never_the_net_price_or_the_markup()
    {
        var offer = Selection(Charges(20m, 5m));
        offer.Revalidate(SelectedOfferStateTests.Current(270m), Charges(20m, 9m), _now);

        var problem = SelectedOfferProblems.For(new SelectedOfferFailure.PriceChanged(offer)).ShouldBeOfType<ProblemHttpResult>().ProblemDetails;

        problem.Type.ShouldBe("price-changed");
        problem.Extensions["previousTotalPrice"].ShouldBe(new MoneyResponse("295", "XTS"));
        problem.Extensions["newTotalPrice"].ShouldBe(new MoneyResponse("299", "XTS"));
        problem.Extensions["previousServiceFee"].ShouldBe(new MoneyResponse("5", "XTS"));
        problem.Extensions["newServiceFee"].ShouldBe(new MoneyResponse("9", "XTS"));
        var json = JsonSerializer.Serialize(problem.Extensions);
        json.ShouldNotContain("\"270\"");
        json.ShouldNotContain("markup", Case.Insensitive);
    }

    [Fact]
    public void Confirmed_responses_show_customer_totals_and_the_fee_only()
    {
        var offer = Selection(Charges(20m, 5m));
        offer.Revalidate(SelectedOfferStateTests.Current(270m), Charges(20m, 5m), _now);

        var confirmed = ConfirmedFlightOfferResponse.From(offer);

        (confirmed.TotalPrice, confirmed.SelectedTotalPrice, confirmed.ServiceFee).ShouldBe(
            (new MoneyResponse("295", "XTS"), new MoneyResponse("295", "XTS"), new MoneyResponse("5", "XTS")));
        JsonSerializer.Serialize(confirmed).ShouldNotContain("markup", Case.Insensitive);
    }

    [Fact]
    public void Charges_round_trip_through_their_stored_json_exactly()
    {
        var charges = new OfferCharges(Xts(25.125m), Xts(4.5m), [Xts(10.0625m), Xts(5m)], _rule, 3);

        var read = ChargesSnapshotJson.Read(ChargesSnapshotJson.Write(charges));

        (read.Markup, read.ServiceFee, read.RuleId, read.RuleVersion).ShouldBe((Xts(25.125m), Xts(4.5m), _rule, 3));
        read.PerPersonMarkups.ShouldBe([Xts(10.0625m), Xts(5m)]);
    }

    // --- Helpers ---

    private static Money Xts(decimal amount) => new(amount, new CurrencyCode("XTS"));

    private static OfferCharges Charges(decimal markup, decimal fee, int version = 1) => new(Xts(markup), Xts(fee), [], _rule, version);

    private static SelectedOffer Selection(OfferCharges charges) =>
        SelectedOffer.Select(Guid.NewGuid(), Guid.NewGuid(), SelectedOfferStateTests.Criteria(), SelectedOfferStateTests.Current(270m), charges, _now.AddMinutes(-5), SelectedOfferStateTests.Customer);

    private static FlightSearchCriteria SearchCriteria() =>
        new(new AirportCode("LHR"), new AirportCode("JFK"), new DateOnly(2027, 3, 20), null, new PassengerMix(1), CabinClass.Economy);

    // 2 adults at 100 + 20 and 1 infant at 20 + 10, or adults only: 270 in all.
    private static FlightPriceBreakdown Breakdown(int adults, int infants = 0) => infants == 0
        ? new FlightPriceBreakdown([new PassengerFare(PassengerType.Adult, adults, Xts(250m / adults), Xts(20m / adults))])
        : new FlightPriceBreakdown([
            new PassengerFare(PassengerType.Adult, adults, Xts(100m), Xts(20m)),
            new PassengerFare(PassengerType.Infant, infants, Xts(20m), Xts(10m))]);

    private static FlightOffer BreakdownOffer() =>
        SelectedOfferStateTests.Current(270m) with { Fare = new FlightFare { PriceBreakdown = Breakdown(adults: 2, infants: 1) } };

    private static SearchFlightsHandler SearchHandler(IReadOnlyList<FlightOffer> offers, FakeCustomerPricing pricing) => new(
        new FlightProviders([new SearchingProvider(offers)]),
        new FlightSearchCache(SearchFlightsHandlerTests.NewCache(), NullLogger<FlightSearchCache>.Instance),
        pricing,
        BookingWindowTests.At(new FakeTimeProvider(_now)),
        new FakeTimeProvider(_now),
        NullLogger<SearchFlightsHandler>.Instance);

    private static async Task<(FlightSearchCache Cache, Guid SearchId, Guid OfferId)> CachedSearch(FlightOffer offer)
    {
        var cache = new FlightSearchCache(SearchFlightsHandlerTests.NewCache(), NullLogger<FlightSearchCache>.Instance);
        var search = new CachedFlightSearch(Guid.NewGuid(), SelectedOfferStateTests.Criteria(), [new CachedFlightOffer(Guid.NewGuid(), offer)]);
        (await cache.StoreAsync(search, TimeSpan.FromMinutes(10), TestContext.Current.CancellationToken)).ShouldBeTrue();
        return (cache, search.SearchId, search.Offers[0].OfferId);
    }

    private static RevalidateSelectedOfferHandler Revalidation(ISelectedOfferStore store, FakeCustomerPricing pricing) =>
        new(store, new FlightProviders([new RevalidatingProvider()]), pricing, BookingWindowTests.At(new FakeTimeProvider(_now)), new FakeTimeProvider(_now));

    private sealed class RecordingStore(SelectedOffer? offer = null) : ISelectedOfferStore
    {
        public List<SelectedOffer> Added { get; } = [];

        public int Saves { get; private set; }

        public Task<SelectedOffer?> FindAsync(Guid searchId, Guid offerId, string? customerId, CancellationToken cancellationToken) => Task.FromResult<SelectedOffer?>(null);

        public Task<bool> TryAddAsync(SelectedOffer added, CancellationToken cancellationToken)
        {
            Added.Add(added);
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<SelectedOffer>> FindByIdsAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SelectedOffer?> FindByIdAsync(Guid selectedOfferId, CancellationToken cancellationToken) => Task.FromResult(offer?.Id == selectedOfferId ? offer : null);

        public Task<SelectedOffer?> FindForUpdateAsync(Guid selectedOfferId, CancellationToken cancellationToken) => FindByIdAsync(selectedOfferId, cancellationToken);

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.FromResult(true);
        }
    }

    /// <summary>The stub provider's offers at search, and the same 270 XTS offer at revalidation.</summary>
    private class RevalidatingProvider : IFlightProvider
    {
        public FlightProviderCapabilities Capabilities => TestCapabilities.All;

        public string Id => "stub";

        public virtual Task<Result<FlightSearchResult, ProviderError>> SearchAsync(FlightSearchCriteria criteria, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<FlightOffer, ProviderError>> RevalidateAsync(ProviderOfferRef offer, CancellationToken cancellationToken) =>
            Task.FromResult(Result<FlightOffer, ProviderError>.Success(SelectedOfferStateTests.Current(270m, _now.AddMinutes(40))));

        public Task<Result<FlightBookingConfirmation, ProviderError>> BookAsync(FlightBookingDetails request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<FlightBookingLookup, ProviderError>> RetrieveBookingAsync(ClientReference clientReference, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class SearchingProvider(IReadOnlyList<FlightOffer> offers) : RevalidatingProvider
    {
        public override Task<Result<FlightSearchResult, ProviderError>> SearchAsync(FlightSearchCriteria criteria, CancellationToken cancellationToken) =>
            Task.FromResult(Result<FlightSearchResult, ProviderError>.Success(new FlightSearchResult(offers)));
    }
}
