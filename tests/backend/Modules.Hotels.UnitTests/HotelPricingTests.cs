using System.Text.Json;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Hotels.Application;
using TravelBooking.Modules.Hotels.Domain;
using TravelBooking.Modules.Hotels.Infrastructure;
using TravelBooking.Modules.Hotels.Ports;
using TravelBooking.Modules.Pricing.Contracts;

namespace TravelBooking.Modules.Hotels.UnitTests;

/// <summary>
/// Our markup and service fee on hotel stays (ADR 0038): on the prepaid total only, priced at search, selection and
/// revalidation with the current rules, compared at revalidation like the supplier's price (F-05), adopted with an
/// accepted quote, and failing closed (F-06).
/// </summary>
public sealed class HotelPricingTests
{
    private static readonly DateTimeOffset _now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly HotelSearchCriteria _criteria = new("PAR", new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 13), 2, [7]);
    private static readonly Guid _rule = FakeCustomerPricing.RuleId;

    [Fact]
    public void A_selection_keeps_its_charges_and_its_customer_total()
    {
        var selection = Select(Offer(300m), Charges(30m, 6m));

        selection.AgreedPrice.ShouldBe(Xts(300m));
        (selection.CustomerAgreedTotal, selection.CustomerSelectedTotal).ShouldBe((Xts(336m), Xts(336m)));
        (selection.Charges.RuleId, selection.Charges.RuleVersion).ShouldBe((_rule, 1));
    }

    [Fact]
    public void The_same_price_terms_and_charges_confirm()
    {
        var selection = Select(Offer(300m), Charges(30m, 6m));

        selection.Revalidate(Offer(300m), Charges(30m, 6m, version: 2), _now);

        selection.Status.ShouldBe(HotelSelectionStatus.Confirmed);
        (selection.CustomerAgreedTotal, selection.Charges.RuleVersion).ShouldBe((Xts(336m), 1));
    }

    [Fact]
    public void F05_a_fee_change_at_the_same_supplier_price_and_terms_is_a_quote_and_accepting_it_adopts_the_charges()
    {
        var selection = Select(Offer(300m), Charges(30m, 6m));

        selection.Revalidate(Offer(300m), Charges(30m, 9m, version: 2), _now);

        selection.Status.ShouldBe(HotelSelectionStatus.PriceChanged);
        selection.TermsChanged.ShouldBeFalse();
        (selection.CustomerAgreedTotal, selection.CustomerQuotedTotal).ShouldBe((Xts(336m), Xts(339m)));
        var quote = selection.PriceQuoteId!.Value;

        selection.Revalidate(Offer(300m), Charges(30m, 9m, version: 2), _now);
        selection.PriceQuoteId.ShouldBe(quote); // the same quote again

        selection.AcceptPrice(quote, _now).IsSuccess.ShouldBeTrue();
        (selection.CustomerAgreedTotal, selection.Charges.ServiceFee, selection.Charges.RuleVersion).ShouldBe((Xts(339m), Xts(9m), 2));
        selection.CustomerSelectedTotal.ShouldBe(Xts(336m));
        selection.QuotedCharges.ShouldBeNull();
    }

    [Fact]
    public void Changed_charges_on_a_pending_quote_make_a_new_quote()
    {
        var selection = Select(Offer(300m), Charges(30m, 6m));
        selection.Revalidate(Offer(300m), Charges(30m, 9m), _now);
        var quote = selection.PriceQuoteId;

        selection.Revalidate(Offer(300m), Charges(35m, 9m), _now);

        selection.PriceQuoteId.ShouldNotBe(quote);
        selection.AcceptPrice(quote!.Value, _now).Error.ShouldBe(HotelPriceAcceptanceFailure.StaleQuote);
    }

    [Fact]
    public void Charges_in_another_currency_than_the_price_are_refused_never_converted() =>
        Should.Throw<ArgumentException>(() => Select(Offer(300m), SelectionCharges.None(new CurrencyCode("EUR"))));

    [Fact]
    public async Task Search_totals_include_the_charges_on_the_prepaid_total_only_in_one_pricing_call()
    {
        var pricing = new FakeCustomerPricing { MarkupPerPassenger = 30m, ServiceFee = 6m };
        var offers = new[] { Offer(300m) with { FeesAtProperty = Xts(12m) }, Offer(200m) };

        var result = await SearchHandler(offers, pricing).HandleAsync(_criteria, TestContext.Current.CancellationToken);

        pricing.Calls.ShouldBe(1);
        pricing.Requests.Select(r => (r.Product, r.SupplierTotal, r.Passengers, r.Origin, r.Cabin)).ShouldBe(
            [(PricingProduct.Hotel, Xts(300m), 1, (string?)null, (PricingCabin?)null), (PricingProduct.Hotel, Xts(200m), 1, null, null)]); // never the fees at the property
        var response = Endpoints.HotelSearchResponse.From(result.Value.Search, result.Value.Charges);
        response.Offers.Select(o => (o.TotalPrice.Amount, o.ServiceFee.Amount, o.FeesAtProperty?.Amount)).ShouldBe(
            [("336.00", "6.00", "12.00"), ("236.00", "6.00", null)]);
    }

    [Fact]
    public async Task F06_search_selection_and_revalidation_fail_closed_when_the_pricing_rules_cannot_be_read()
    {
        var unavailable = new FakeCustomerPricing { Unavailable = true };
        await Should.ThrowAsync<PricingUnavailableException>(() =>
            SearchHandler([Offer(300m)], unavailable).HandleAsync(_criteria, TestContext.Current.CancellationToken));

        var cache = NewCache();
        var search = new CachedHotelSearch(Guid.NewGuid(), _criteria, [new CachedHotelOffer(Guid.NewGuid(), Offer(300m))]);
        await cache.StoreAsync(search, TimeSpan.FromMinutes(10), TestContext.Current.CancellationToken);
        var adds = new AddCountingStore();
        await Should.ThrowAsync<PricingUnavailableException>(() =>
            new SelectHotelOfferHandler(cache, adds, unavailable, new FakeTimeProvider(_now)).HandleAsync(search.SearchId, search.Offers[0].OfferId, "cust-1", TestContext.Current.CancellationToken));
        adds.Adds.ShouldBe(0);

        var selection = Select(Offer(300m), Charges(30m, 6m));
        var store = new AddCountingStore(selection);
        await Should.ThrowAsync<PricingUnavailableException>(() =>
            new RevalidateHotelSelectionHandler(store, new HotelProviders([new Provider([])]), unavailable, new FakeTimeProvider(_now))
                .HandleAsync(selection.Id, "cust-1", TestContext.Current.CancellationToken));
        (selection.Status, store.Saves).ShouldBe((HotelSelectionStatus.Selected, 0));
    }

    [Fact]
    public async Task A_bookable_stay_carries_the_customer_total_and_its_composition()
    {
        var selection = Select(Offer(300m), Charges(30m, 6m));
        var store = new AddCountingStore(selection);
        var providers = new HotelProviders([new Provider([])]);
        var pricing = new FakeCustomerPricing { MarkupPerPassenger = 30m, ServiceFee = 6m };
        var revalidation = new RevalidateHotelSelectionHandler(store, providers, pricing, new FakeTimeProvider(_now));

        var bookable = (await new HotelSelections(store, revalidation, providers, new FakeTimeProvider(_now)).RevalidateAsync(selection.Id, "cust-1", TestContext.Current.CancellationToken)).Value;

        (bookable.AgreedTotalPrice, bookable.SupplierPrice, bookable.Markup, bookable.ServiceFee).ShouldBe((Xts(336m), Xts(300m), Xts(30m), Xts(6m)));
        (bookable.PricingRuleId, bookable.PricingRuleVersion).ShouldBe((_rule, 1));
    }

    [Fact]
    public void The_price_changed_problem_and_responses_show_customer_totals_and_fees_never_the_net_price_or_the_markup()
    {
        var selection = Select(Offer(300m), Charges(30m, 6m));
        selection.Revalidate(Offer(300m), Charges(30m, 9m), _now);

        var selected = Endpoints.SelectedHotelOfferResponse.From(selection);

        (selected.TotalPrice.Amount, selected.ServiceFee.Amount).ShouldBe(("336.00", "6.00"));
        var json = JsonSerializer.Serialize(selected);
        json.ShouldNotContain("\"300.00\"");
        json.ShouldNotContain("markup", Case.Insensitive);
    }

    [Fact]
    public void Charges_round_trip_through_their_stored_json_exactly()
    {
        var read = SelectionChargesJson.Read(SelectionChargesJson.Write(new SelectionCharges(Xts(30.125m), Xts(6m), _rule, 4)));

        read.ShouldBe(new SelectionCharges(Xts(30.125m), Xts(6m), _rule, 4));
    }

    private static Money Xts(decimal amount) => new(amount, new CurrencyCode("XTS"));

    private static SelectionCharges Charges(decimal markup, decimal fee, int version = 1) => new(Xts(markup), Xts(fee), _rule, version);

    private static HotelSelection Select(HotelOffer offer, SelectionCharges charges) =>
        HotelSelection.Select(Guid.NewGuid(), Guid.NewGuid(), _criteria, offer, charges, _now.AddMinutes(-1), "cust-1");

    private static HotelOffer Offer(decimal total) => new(
        new HotelOfferRef("stub", $"token-{total}"),
        new HotelProperty("p-1", "Hotel A", "1 Street", "PAR", "FR", 4m, "Europe/Paris"),
        "Double room",
        BoardBasis.Breakfast,
        Xts(total),
        null,
        CancellationPolicy.FreeUntil(_now.AddDays(30), Xts(100m)),
        _now.AddMinutes(30));

    private static HotelSearchCache NewCache() =>
        new(new ServiceCollection().AddHybridCache().Services.BuildServiceProvider().GetRequiredService<HybridCache>(), NullLogger<HotelSearchCache>.Instance);

    private static SearchHotelsHandler SearchHandler(IReadOnlyList<HotelOffer> offers, FakeCustomerPricing pricing) =>
        new(new HotelProviders([new Provider(offers)]), NewCache(), pricing, new FakeTimeProvider(_now), NullLogger<SearchHotelsHandler>.Instance);

    private sealed class Provider(IReadOnlyList<HotelOffer> offers) : IHotelProvider
    {
        public string Id => "stub";

        public Task<Result<HotelSearchResult, ProviderError>> SearchAsync(HotelSearchCriteria criteria, CancellationToken cancellationToken) =>
            Task.FromResult(Result<HotelSearchResult, ProviderError>.Success(new HotelSearchResult(offers)));

        public Task<Result<HotelOffer, ProviderError>> RevalidateAsync(HotelOfferRef offer, CancellationToken cancellationToken) =>
            Task.FromResult(Result<HotelOffer, ProviderError>.Success(Offer(300m)));

        public Task<Result<HotelBookingConfirmation, ProviderError>> BookAsync(HotelBookingDetails details, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<HotelBookingLookup, ProviderError>> RetrieveBookingAsync(string clientReference, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class AddCountingStore(HotelSelection? selection = null) : IHotelSelectionStore
    {
        public int Adds { get; private set; }

        public int Saves { get; private set; }

        public Task<HotelSelection?> FindAsync(Guid searchId, Guid offerId, string? customerId, CancellationToken cancellationToken) => Task.FromResult<HotelSelection?>(null);

        public Task<bool> TryAddAsync(HotelSelection added, CancellationToken cancellationToken)
        {
            Adds++;
            return Task.FromResult(true);
        }

        public Task<HotelSelection?> FindForUpdateAsync(Guid selectionId, CancellationToken cancellationToken) =>
            Task.FromResult(selection?.Id == selectionId ? selection : null);

        public Task<IReadOnlyList<HotelSelection>> FindByIdsAsync(IReadOnlyCollection<Guid> selectionIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<HotelSelection?> FindByIdAsync(Guid selectionId, CancellationToken cancellationToken) => FindForUpdateAsync(selectionId, cancellationToken);

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.FromResult(true);
        }
    }
}
