using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.ProviderContracts.Flights;

/// <summary>
/// Search and revalidation semantics every <see cref="IFlightProvider"/> must honour, mocks included (ADR 0004: mock parity).
/// An implementation inherits this class and supplies a provider plus its clock. Real adapters run it against
/// their sandbox (nightly); mocks run it on every PR. Only assert what is true of real flights: local times are in
/// different zones, so arrival is NOT required to be after departure here.
/// </summary>
public abstract class FlightProviderSearchContract
{
    protected abstract IFlightProvider Provider { get; }

    protected abstract DateTimeOffset Now { get; }

    /// <summary>
    /// Whether the adapter implements booking and lookup. Adapters mapped only for search and revalidation (Q6) run the
    /// search half of the contract; the booking half is skipped, never passed.
    /// </summary>
    protected virtual bool SupportsBooking => Provider.Capabilities.Implements(ProviderOperation.Book) && Provider.Capabilities.Implements(ProviderOperation.RetrieveBooking);

    protected void SkipUnlessBooking()
    {
        if (!SupportsBooking)
        {
            Assert.Skip($"{Provider.Id} does not implement booking yet (stage {Provider.Capabilities.Stage}).");
        }
    }

    /// <summary>Whether the adapter issues tickets and cancels bookings (ADR 0036); skipped, never passed, when it does not.</summary>
    protected virtual bool SupportsFulfilment =>
        SupportsBooking && Provider.Capabilities.Implements(ProviderOperation.IssueTickets) && Provider.Capabilities.Implements(ProviderOperation.CancelBooking);

    protected void SkipUnlessFulfilment()
    {
        if (!SupportsFulfilment)
        {
            Assert.Skip($"{Provider.Id} does not implement ticketing and cancellation yet (stage {Provider.Capabilities.Stage}).");
        }
    }

    protected FlightSearchCriteria OneWay(PassengerMix? passengers = null, CabinClass cabin = CabinClass.Economy) =>
        new(new AirportCode("LHR"), new AirportCode("JFK"), Today.AddDays(30), null, passengers ?? new PassengerMix(1), cabin);

    protected FlightSearchCriteria RoundTrip() =>
        new(new AirportCode("LHR"), new AirportCode("JFK"), Today.AddDays(30), Today.AddDays(37), new PassengerMix(2, 1, 1), CabinClass.Economy);

    private DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);

    [Fact]
    public async Task One_way_offers_match_the_criteria()
    {
        var criteria = OneWay();

        var offers = await SearchOffers(criteria);

        offers.ShouldNotBeEmpty();
        foreach (var offer in offers)
        {
            offer.Slices.Count.ShouldBe(1);
            AssertSlice(offer.Slices[0], criteria.Origin, criteria.Destination, criteria.DepartureDate);
        }
    }

    [Fact]
    public async Task Round_trip_offers_have_an_outbound_and_a_return_slice()
    {
        var criteria = RoundTrip();

        var offers = await SearchOffers(criteria);

        offers.ShouldNotBeEmpty();
        foreach (var offer in offers)
        {
            offer.Slices.Count.ShouldBe(2);
            AssertSlice(offer.Slices[0], criteria.Origin, criteria.Destination, criteria.DepartureDate);
            AssertSlice(offer.Slices[1], criteria.Destination, criteria.Origin, criteria.ReturnDate!.Value);
        }
    }

    [Fact]
    public async Task Offers_are_priced_unexpired_and_uniquely_referenced()
    {
        var offers = await SearchOffers(OneWay());

        offers.ShouldAllBe(o => o.TotalPrice.Amount > 0 && o.TotalPrice.Currency.Value.Length == 3);
        offers.ShouldAllBe(o => o.ExpiresAt > Now);
        offers.ShouldAllBe(o => o.Reference.ProviderId == Provider.Id && !string.IsNullOrWhiteSpace(o.Reference.Value));
        offers.Select(o => o.Reference.Value).ShouldBeUnique();
    }

    // Fare facts are optional (suppliers differ), but whatever an adapter states must be consistent with the search.
    [Fact]
    public async Task Stated_fare_facts_are_consistent_with_the_search()
    {
        var criteria = RoundTrip();
        var offers = await SearchOffers(criteria);

        foreach (var offer in offers)
        {
            if (offer.Fare.PriceBreakdown is { } breakdown)
            {
                breakdown.Total.ShouldBe(offer.TotalPrice);
                breakdown.Passengers.Where(p => p.Type == PassengerType.Adult).Sum(p => p.Count).ShouldBe(criteria.Passengers.Adults);
                breakdown.Passengers.Where(p => p.Type == PassengerType.Child).Sum(p => p.Count).ShouldBe(criteria.Passengers.Children);
                breakdown.Passengers.Where(p => p.Type == PassengerType.Infant).Sum(p => p.Count).ShouldBe(criteria.Passengers.Infants);
            }

            offer.Fare.TicketingDeadline?.ShouldBeGreaterThan(Now);
            offer.Fare.ValidatingCarrier?.Length.ShouldBeInRange(2, 3);
            offer.Slices.SelectMany(s => s.Segments).ShouldAllBe(s => s.Duration == null || s.Duration > TimeSpan.Zero);
            offer.Slices.SelectMany(s => s.Segments).ShouldAllBe(s => s.OperatingCarrier == null || s.OperatingCarrier != s.MarketingCarrier);
        }
    }

    [Fact]
    public async Task Differently_priced_searches_never_share_offer_references()
    {
        var economy = await SearchOffers(OneWay());
        var business = await SearchOffers(OneWay(cabin: CabinClass.Business));
        var twoAdults = await SearchOffers(OneWay(new PassengerMix(2)));

        var references = economy.Concat(business).Concat(twoAdults).Select(o => o.Reference.Value).ToList();
        references.ShouldBeUnique();
    }

    [Fact]
    public async Task Cancellation_is_honoured()
    {
        var provider = Provider; // outside the assertion, so an unavailable provider skips rather than fails
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => provider.SearchAsync(OneWay(), cancelled.Token));
    }

    [Fact]
    public async Task Revalidating_a_fresh_offer_returns_the_same_itinerary_priced_and_unexpired()
    {
        var offer = (await SearchOffers(RoundTrip()))[0];

        var result = await Provider.RevalidateAsync(offer.Reference, TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue(result.IsSuccess ? string.Empty : $"Revalidation failed: {result.Error}");
        result.Value.Reference.ProviderId.ShouldBe(Provider.Id);
        result.Value.TotalPrice.Amount.ShouldBeGreaterThan(0);
        result.Value.ExpiresAt.ShouldBeGreaterThan(Now);
        Itinerary(result.Value).ShouldBe(Itinerary(offer));
    }

    [Fact]
    public async Task Revalidation_is_a_repeatable_read()
    {
        var offer = (await SearchOffers(OneWay()))[0];

        var first = await Provider.RevalidateAsync(offer.Reference, TestContext.Current.CancellationToken);
        var second = await Provider.RevalidateAsync(offer.Reference, TestContext.Current.CancellationToken);

        second.IsSuccess.ShouldBe(first.IsSuccess);
        second.Value.TotalPrice.ShouldBe(first.Value.TotalPrice);
    }

    [Fact]
    public async Task An_unrecognised_reference_is_an_error_not_an_exception()
    {
        var result = await Provider.RevalidateAsync(new ProviderOfferRef(Provider.Id, "not-an-offer-reference"), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Kind.ShouldBeOneOf(ProviderErrorKind.InvalidRequest, ProviderErrorKind.OfferExpired);
    }

    [Fact]
    public async Task Revalidation_honours_cancellation()
    {
        var offer = (await SearchOffers(OneWay()))[0];
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => Provider.RevalidateAsync(offer.Reference, cancelled.Token));
    }

    [Fact]
    public async Task Booking_a_revalidated_offer_is_found_again_by_our_reference()
    {
        SkipUnlessBooking();
        var (request, _) = await BookableOffer();

        var booked = await Provider.BookAsync(request, TestContext.Current.CancellationToken);
        var lookup = await Provider.RetrieveBookingAsync(request.ClientReference, TestContext.Current.CancellationToken);

        booked.IsSuccess.ShouldBeTrue(booked.IsSuccess ? string.Empty : $"Booking failed: {booked.Error}");
        booked.Value.ClientReference.ShouldBe(request.ClientReference);
        booked.Value.Booking.ProviderId.ShouldBe(Provider.Id);
        booked.Value.Booking.Value.ShouldNotBeNullOrWhiteSpace();
        booked.Value.TotalPrice.ShouldBe(request.ExpectedTotalPrice);
        lookup.Value.Booking.ShouldNotBeNull().Booking.ShouldBe(booked.Value.Booking);
    }

    [Fact]
    public async Task Booking_again_with_the_same_reference_never_creates_a_second_booking()
    {
        SkipUnlessBooking();
        var (request, _) = await BookableOffer();

        var first = await Provider.BookAsync(request, TestContext.Current.CancellationToken);
        var second = await Provider.BookAsync(request, TestContext.Current.CancellationToken);

        first.IsSuccess.ShouldBeTrue();
        if (second.IsSuccess)
        {
            second.Value.Booking.ShouldBe(first.Value.Booking);
        }

        var lookup = await Provider.RetrieveBookingAsync(request.ClientReference, TestContext.Current.CancellationToken);
        lookup.Value.Booking.ShouldNotBeNull().Booking.ShouldBe(first.Value.Booking);
    }

    [Fact]
    public async Task Parallel_bookings_with_one_reference_make_exactly_one_booking()
    {
        SkipUnlessBooking();
        var (request, _) = await BookableOffer();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Provider.BookAsync(request, TestContext.Current.CancellationToken)));

        var lookup = await Provider.RetrieveBookingAsync(request.ClientReference, TestContext.Current.CancellationToken);
        var booking = lookup.Value.Booking.ShouldNotBeNull().Booking;
        results.Where(r => r.IsSuccess).ShouldAllBe(r => r.Value.Booking == booking);
    }

    [Fact]
    public async Task The_same_reference_with_other_details_never_books_the_new_details()
    {
        SkipUnlessBooking();
        var (request, _) = await BookableOffer();
        var first = await Provider.BookAsync(request, TestContext.Current.CancellationToken);
        var (other, _) = await BookableOffer();

        var replay = await Provider.BookAsync(other with { ClientReference = request.ClientReference, Passengers = [Passenger(PassengerType.Adult, "Someone")] }, TestContext.Current.CancellationToken);

        if (replay.IsSuccess)
        {
            replay.Value.Booking.ShouldBe(first.Value.Booking);
            replay.Value.TotalPrice.ShouldBe(first.Value.TotalPrice);
        }
    }

    [Fact]
    public async Task A_booking_at_a_price_other_than_the_agreed_one_is_not_made()
    {
        SkipUnlessBooking();
        var (request, _) = await BookableOffer();
        var wrongPrice = request with { ExpectedTotalPrice = request.ExpectedTotalPrice with { Amount = request.ExpectedTotalPrice.Amount + 1m } };

        var booked = await Provider.BookAsync(wrongPrice, TestContext.Current.CancellationToken);

        booked.IsSuccess.ShouldBeFalse();
        booked.Error.Kind.ShouldBe(ProviderErrorKind.PriceChanged);
        (await Provider.RetrieveBookingAsync(request.ClientReference, TestContext.Current.CancellationToken)).Value.Found.ShouldBeFalse();
    }

    /// <summary>
    /// The logs the provider writes to, for F-81; an implementation composed with a logger factory returns its capture.
    /// A provider that writes no logs (the mocks) returns the default, empty capture.
    /// </summary>
    protected virtual CapturingLoggerProvider Logs { get; } = new();

    [Fact]
    public async Task F81_booking_and_failures_log_no_traveller_data()
    {
        SkipUnlessBooking();
        var (request, _) = await BookableOffer("Examplesson");
        var withPii = request with { Passengers = [new FlightPassenger(PassengerType.Adult, "Testina", "Examplesson")] };

        var booked = await Provider.BookAsync(withPii, TestContext.Current.CancellationToken);
        var refused = await Provider.BookAsync(
            withPii with { ClientReference = NewReference(), Passengers = [.. withPii.Passengers, new FlightPassenger(PassengerType.Adult, "Testina", "Examplesson")] },
            TestContext.Current.CancellationToken);

        booked.IsSuccess.ShouldBeTrue(booked.IsSuccess ? string.Empty : $"Booking failed: {booked.Error.Kind}");
        refused.Error.Message.ShouldNotContain("Examplesson");
        refused.Error.Message.ShouldNotContain("Testina");
        Logs.Leaks().ShouldBeEmpty();
    }

    [Fact]
    public async Task Passengers_that_do_not_match_the_offer_are_an_invalid_request()
    {
        SkipUnlessBooking();
        var (request, _) = await BookableOffer();
        var extraAdult = request with { Passengers = [.. request.Passengers, Passenger(PassengerType.Adult, "Second")] };

        var booked = await Provider.BookAsync(extraAdult, TestContext.Current.CancellationToken);

        booked.Error.Kind.ShouldBe(ProviderErrorKind.InvalidRequest);
    }

    [Fact]
    public async Task Looking_up_an_unknown_reference_is_a_definite_not_found()
    {
        SkipUnlessBooking();
        var lookup = await Provider.RetrieveBookingAsync(NewReference(), TestContext.Current.CancellationToken);

        lookup.IsSuccess.ShouldBeTrue(lookup.IsSuccess ? string.Empty : $"Lookup failed: {lookup.Error}");
        lookup.Value.Found.ShouldBeFalse();
    }

    [Fact]
    public async Task Booking_and_lookup_honour_cancellation()
    {
        SkipUnlessBooking();
        var (request, _) = await BookableOffer();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => Provider.BookAsync(request, cancelled.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => Provider.RetrieveBookingAsync(request.ClientReference, cancelled.Token));
    }

    // ---------- Ticketing and cancellation (ADR 0036) ----------

    [Fact]
    public async Task Issued_tickets_belong_to_our_booking_and_the_lookup_shows_them()
    {
        SkipUnlessFulfilment();
        var booked = await Booked();

        var issued = await Provider.IssueTicketsAsync(Ticketing(booked), TestContext.Current.CancellationToken);
        var lookup = await Provider.RetrieveBookingAsync(booked.ClientReference, TestContext.Current.CancellationToken);

        issued.IsSuccess.ShouldBeTrue(issued.IsSuccess ? string.Empty : $"Ticketing failed: {issued.Error}");
        (issued.Value.ClientReference, issued.Value.Booking).ShouldBe((booked.ClientReference, booked.Booking));
        issued.Value.TicketNumbers.ShouldNotBeEmpty();
        issued.Value.TicketNumbers.ShouldAllBe(n => !string.IsNullOrWhiteSpace(n));
        var found = lookup.Value.Booking.ShouldNotBeNull();
        found.Ticketing.ShouldBe(TicketingStatus.Issued);
        found.TicketNumbers.ShouldBe(issued.Value.TicketNumbers);
    }

    [Fact]
    public async Task Asking_again_for_issued_tickets_never_issues_a_second_set()
    {
        SkipUnlessFulfilment();
        var booked = await Booked();

        var first = await Provider.IssueTicketsAsync(Ticketing(booked), TestContext.Current.CancellationToken);
        var second = await Provider.IssueTicketsAsync(Ticketing(booked), TestContext.Current.CancellationToken);

        first.IsSuccess.ShouldBeTrue();
        if (second.IsSuccess)
        {
            second.Value.TicketNumbers.ShouldBe(first.Value.TicketNumbers);
        }
    }

    [Fact]
    public async Task Tickets_are_never_issued_above_the_agreed_price()
    {
        SkipUnlessFulfilment();
        var booked = await Booked();
        var request = Ticketing(booked) with { MaximumTotalPrice = booked.TotalPrice with { Amount = booked.TotalPrice.Amount - 1m } };

        var issued = await Provider.IssueTicketsAsync(request, TestContext.Current.CancellationToken);

        issued.IsSuccess.ShouldBeFalse();
        (await Provider.RetrieveBookingAsync(booked.ClientReference, TestContext.Current.CancellationToken)).Value.Booking.ShouldNotBeNull()
            .Ticketing.ShouldBe(TicketingStatus.Pending);
    }

    [Fact]
    public async Task Ticketing_an_unknown_booking_is_an_error_not_an_exception()
    {
        SkipUnlessFulfilment();
        var booked = await Booked();

        var issued = await Provider.IssueTicketsAsync(
            new FlightTicketingDetails(NewReference(), booked.Booking, booked.TotalPrice), TestContext.Current.CancellationToken);

        issued.IsSuccess.ShouldBeFalse();
    }

    [Fact]
    public async Task An_unticketed_booking_is_cancelled_once_and_never_ticketed_afterwards()
    {
        SkipUnlessFulfilment();
        var booked = await Booked();

        var cancelled = await Provider.CancelBookingAsync(new FlightCancellationDetails(booked.ClientReference, booked.Booking), TestContext.Current.CancellationToken);
        var again = await Provider.CancelBookingAsync(new FlightCancellationDetails(booked.ClientReference, booked.Booking), TestContext.Current.CancellationToken);
        var issued = await Provider.IssueTicketsAsync(Ticketing(booked), TestContext.Current.CancellationToken);
        var lookup = await Provider.RetrieveBookingAsync(booked.ClientReference, TestContext.Current.CancellationToken);

        cancelled.IsSuccess.ShouldBeTrue(cancelled.IsSuccess ? string.Empty : $"Cancellation failed: {cancelled.Error}");
        cancelled.Value.Kind.ShouldBe(FlightCancellationKind.BookingCancelled);
        cancelled.Value.Booking.ShouldBe(booked.Booking);
        if (again.IsSuccess)
        {
            again.Value.Kind.ShouldBe(cancelled.Value.Kind);
        }

        issued.IsSuccess.ShouldBeFalse();
        (lookup.Value.Booking?.State ?? FlightBookingState.Cancelled).ShouldBe(FlightBookingState.Cancelled);
    }

    [Fact]
    public async Task A_cancellation_quote_is_a_read_that_matches_what_the_cancellation_does()
    {
        SkipUnlessFulfilment();
        if (!Provider.Capabilities.Implements(ProviderOperation.QuoteCancellation))
        {
            Assert.Skip($"{Provider.Id} gives no cancellation quote (ADR 0037).");
        }

        var booked = await Booked();
        var request = new FlightCancellationDetails(booked.ClientReference, booked.Booking);

        var quote = await Provider.QuoteCancellationAsync(request, TestContext.Current.CancellationToken);
        var lookup = await Provider.RetrieveBookingAsync(booked.ClientReference, TestContext.Current.CancellationToken);
        var cancelled = await Provider.CancelBookingAsync(request, TestContext.Current.CancellationToken);

        quote.IsSuccess.ShouldBeTrue(quote.IsSuccess ? string.Empty : $"Quote failed: {quote.Error}");
        lookup.Value.Booking!.State.ShouldBe(FlightBookingState.Active);
        quote.Value.Kind.ShouldBe(cancelled.Value.Kind);
    }

    [Fact]
    public async Task Add_ons_belong_to_the_offers_own_flights_and_are_priced_in_its_currency()
    {
        if (!Provider.Capabilities.Implements(ProviderOperation.ListAddOns))
        {
            Assert.Skip($"{Provider.Id} offers no add-ons (ADR 0061).");
        }

        var offer = (await SearchOffers(RoundTrip()))[0];

        var result = await Provider.ListAddOnsAsync(offer.Reference, TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue(result.IsSuccess ? string.Empty : $"Add-ons failed: {result.Error}");
        var addOns = result.Value;
        addOns.Flights.ShouldAllBe(f => f.Slice < offer.Slices.Count && f.Segment < offer.Slices[f.Slice].Segments.Count);
        addOns.Bags.ShouldAllBe(b => b.Slice < offer.Slices.Count);
        var maps = addOns.Flights.Where(f => f.SeatMap is not null).Select(f => f.SeatMap!).ToList();
        var seats = maps.SelectMany(m => m.Rows).SelectMany(r => r.Seats).ToList();
        maps.ShouldAllBe(m => m.Rows.All(r => r.Seats.All(s => s.Column.Length > 0 && m.Columns.Contains(s.Column))));
        seats.ShouldAllBe(s => s.Available == (s.Price != null));
        var prices = seats.Where(s => s.Price is not null).Select(s => s.Price!.Value)
            .Concat(addOns.Flights.SelectMany(f => f.Meals).Select(m => m.Price))
            .Concat(addOns.Bags.SelectMany(b => b.Options).Select(o => o.Price))
            .Concat(addOns.Insurance is { } insurance ? [insurance.PricePerTraveller] : []);
        prices.ShouldAllBe(p => p.Currency == offer.TotalPrice.Currency && p.Amount >= 0m);
    }

    [Fact]
    public async Task Ticketing_and_cancellation_honour_cancellation()
    {
        SkipUnlessFulfilment();
        var booked = await Booked();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => Provider.IssueTicketsAsync(Ticketing(booked), cancelled.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => Provider.CancelBookingAsync(new FlightCancellationDetails(booked.ClientReference, booked.Booking), cancelled.Token));
    }

    /// <summary>A booked, unticketed one-adult offer.</summary>
    protected async Task<FlightBookingConfirmation> Booked(string familyName = "Traveller")
    {
        var (request, _) = await BookableOffer(familyName);
        var booked = await Provider.BookAsync(request, TestContext.Current.CancellationToken);
        booked.IsSuccess.ShouldBeTrue(booked.IsSuccess ? string.Empty : $"Booking failed: {booked.Error}");
        booked.Value.Ticketing.ShouldBe(TicketingStatus.Pending);
        return booked.Value;
    }

    [Fact]
    public async Task A_booking_cheaper_than_the_agreed_price_is_ticketed_at_its_own_price()
    {
        SkipUnlessFulfilment();
        var booked = await Booked();
        var request = Ticketing(booked) with { MaximumTotalPrice = booked.TotalPrice with { Amount = booked.TotalPrice.Amount + 1m } };

        var issued = await Provider.IssueTicketsAsync(request, TestContext.Current.CancellationToken);

        issued.IsSuccess.ShouldBeTrue(issued.IsSuccess ? string.Empty : $"Ticketing failed: {issued.Error}");
    }

    protected static FlightTicketingDetails Ticketing(FlightBookingConfirmation booked) => new(booked.ClientReference, booked.Booking, booked.TotalPrice);

    /// <summary>A freshly searched and revalidated one-adult offer, with a booking request at its current price.</summary>
    protected async Task<(FlightBookingDetails Request, FlightOffer Offer)> BookableOffer(string familyName = "Traveller")
    {
        var offer = (await SearchOffers(OneWay()))[0];
        var current = (await Provider.RevalidateAsync(offer.Reference, TestContext.Current.CancellationToken)).Value;
        return (new FlightBookingDetails(NewReference(), current.Reference, current.TotalPrice, [Passenger(PassengerType.Adult, familyName)]), current);
    }

    // Synthetic travellers only (testing rules: no real PII).
    protected static FlightPassenger Passenger(PassengerType type, string familyName) => new(type, "Test", familyName);

    protected static ClientReference NewReference() => new($"test-{Guid.NewGuid():N}");

    protected static string Itinerary(FlightOffer offer) =>
        string.Join(" | ", offer.Slices.Select(slice =>
            string.Join(" ", slice.Segments.Select(s => $"{s.FlightNumber} {s.Origin}-{s.Destination} {s.DepartureLocal:O} {s.ArrivalLocal:O}"))));

    protected async Task<IReadOnlyList<FlightOffer>> SearchOffers(FlightSearchCriteria criteria)
    {
        var result = await Provider.SearchAsync(criteria, TestContext.Current.CancellationToken);
        result.IsSuccess.ShouldBeTrue(result.IsSuccess ? string.Empty : $"Search failed: {result.Error}");
        return result.Value.Offers;
    }

    private static void AssertSlice(FlightSlice slice, AirportCode from, AirportCode to, DateOnly date)
    {
        var segments = slice.Segments;
        segments.ShouldNotBeEmpty();
        segments[0].Origin.ShouldBe(from);
        segments[^1].Destination.ShouldBe(to);
        segments.Zip(segments.Skip(1)).ShouldAllBe(pair => pair.First.Destination == pair.Second.Origin);
        DateOnly.FromDateTime(segments[0].DepartureLocal).ShouldBe(date);
        segments.ShouldAllBe(s => !string.IsNullOrWhiteSpace(s.FlightNumber));
        segments.ShouldAllBe(s => s.DepartureLocal.Kind == DateTimeKind.Unspecified && s.ArrivalLocal.Kind == DateTimeKind.Unspecified);
    }
}
