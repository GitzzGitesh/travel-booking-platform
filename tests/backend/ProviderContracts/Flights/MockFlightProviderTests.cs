using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Integrations.Flights.Mock;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.ProviderContracts.Flights;

/// <summary>The mock passes the shared contract, plus mock-only guarantees: determinism, scenarios, and guards.</summary>
public sealed class MockFlightProviderTests : FlightProviderSearchContract
{
    private static readonly DateTimeOffset _now = new(2027, 1, 15, 9, 0, 0, TimeSpan.Zero);

    protected override IFlightProvider Provider { get; } = Create(MockFlightScenario.Success.ToString());

    protected override DateTimeOffset Now => _now;

    [Fact]
    public async Task Same_criteria_and_clock_give_identical_offers()
    {
        var first = await SearchOffers(RoundTrip());
        var second = await Create(MockFlightScenario.Success.ToString()).SearchAsync(RoundTrip(), TestContext.Current.CancellationToken);

        second.Value.Offers.Select(Describe).ShouldBe(first.Select(Describe));
    }

    [Fact]
    public async Task Offers_expire_thirty_minutes_after_search_and_use_the_test_currency()
    {
        var offers = await SearchOffers(OneWay());

        offers.ShouldAllBe(o => o.ExpiresAt == _now.AddMinutes(30));
        offers.ShouldAllBe(o => o.TotalPrice.Currency.Value == "TND");
    }

    [Fact]
    public async Task Infants_are_cheaper_than_seated_passengers()
    {
        var adultOnly = await SearchOffers(OneWay(new PassengerMix(1)));
        var withInfant = await SearchOffers(OneWay(new PassengerMix(1, 0, 1)));
        var twoAdults = await SearchOffers(OneWay(new PassengerMix(2)));

        withInfant[0].TotalPrice.Amount.ShouldBeGreaterThan(adultOnly[0].TotalPrice.Amount);
        withInfant[0].TotalPrice.Amount.ShouldBeLessThan(twoAdults[0].TotalPrice.Amount);
    }

    [Fact]
    public async Task No_results_scenario_returns_an_empty_success()
    {
        var result = await Create(nameof(MockFlightScenario.NoResults)).SearchAsync(OneWay(), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Offers.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(MockFlightScenario.Unavailable, ProviderErrorKind.Unavailable)]
    [InlineData(MockFlightScenario.RateLimited, ProviderErrorKind.RateLimited)]
    public async Task Failure_scenarios_return_taxonomy_errors(MockFlightScenario scenario, ProviderErrorKind expected)
    {
        var result = await Create(scenario.ToString()).SearchAsync(OneWay(), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Kind.ShouldBe(expected);
    }

    [Fact]
    public async Task Other_destinations_revalidate_at_the_searched_price_with_a_fresh_expiry()
    {
        var clock = new FakeTimeProvider(_now);
        var provider = Create(MockFlightScenario.Success.ToString(), clock: clock);
        var offer = (await provider.SearchAsync(OneWay(), TestContext.Current.CancellationToken)).Value.Offers[1];
        clock.Advance(TimeSpan.FromMinutes(10));

        var revalidated = (await provider.RevalidateAsync(offer.Reference, TestContext.Current.CancellationToken)).Value;

        revalidated.TotalPrice.ShouldBe(offer.TotalPrice);
        revalidated.Reference.ShouldBe(offer.Reference);
        revalidated.ExpiresAt.ShouldBe(_now.AddMinutes(40));
    }

    [Fact]
    public async Task F01_the_price_changed_destination_revalidates_at_a_higher_price()
    {
        var offer = await SearchTo(MockRevalidationScenarios.PriceChangedDestination);

        var revalidated = (await Provider.RevalidateAsync(offer.Reference, TestContext.Current.CancellationToken)).Value;

        // Every passenger's base fare and taxes rescaled (to the cent), and the new total exactly their sum.
        var expected = offer.Fare.PriceBreakdown!.Passengers.Sum(p =>
            p.Count * (decimal.Round(p.BaseFare.Amount * MockRevalidationScenarios.PriceChangeFactor, 2) + decimal.Round(p.TaxesAndFees.Amount * MockRevalidationScenarios.PriceChangeFactor, 2)));
        revalidated.TotalPrice.Currency.ShouldBe(offer.TotalPrice.Currency);
        revalidated.TotalPrice.Amount.ShouldBe(expected);
        revalidated.TotalPrice.Amount.ShouldBeGreaterThan(offer.TotalPrice.Amount);
        revalidated.Fare.PriceBreakdown!.Total.ShouldBe(revalidated.TotalPrice);
        Itinerary(revalidated).ShouldBe(Itinerary(offer));
    }

    [Fact]
    public async Task The_documents_required_destination_revalidates_unchanged_but_requiring_documents()
    {
        var offer = await SearchTo(MockRevalidationScenarios.DocumentsRequiredDestination);
        var ordinary = await SearchTo("JFK");

        var revalidated = (await Provider.RevalidateAsync(offer.Reference, TestContext.Current.CancellationToken)).Value;

        offer.DocumentsRequired.ShouldBeFalse(); // stated at revalidation, as suppliers do
        revalidated.DocumentsRequired.ShouldBeTrue();
        revalidated.TotalPrice.ShouldBe(offer.TotalPrice);
        (await Provider.RevalidateAsync(ordinary.Reference, TestContext.Current.CancellationToken)).Value.DocumentsRequired.ShouldBeFalse();
    }

    [Fact]
    public async Task The_mock_states_every_fare_fact_and_one_codeshare_leg()
    {
        var offers = await SearchOffers(OneWay());

        offers.ShouldAllBe(o => o.Fare.PriceBreakdown != null && o.Fare.ValidatingCarrier == "ZZ" && o.Fare.Baggage != null
            && o.Fare.Conditions.Refund != FareAllowance.NotStated && o.Fare.TicketingDeadline == _now.AddDays(1));
        offers.SelectMany(o => o.Slices.SelectMany(s => s.Segments)).ShouldAllBe(s => s.Duration == new TimeSpan(2, 15, 0) && s.FareBasis != null);
        offers.Take(3).Select(o => o.Slices[0].Segments[0].OperatingCarrier).ShouldBe([null, "ZY", null]);
    }

    // ADR 0056: three departures, each in three fare families that differ in what they include and what changing costs.
    [Fact]
    public async Task Every_departure_is_sold_in_three_fare_families_each_dearer_and_more_flexible()
    {
        var offers = await SearchOffers(OneWay());

        offers.Count.ShouldBe(9);
        foreach (var flight in offers.GroupBy(o => o.Slices[0].Segments[0].FlightNumber))
        {
            var families = flight.OrderBy(o => o.TotalPrice.Amount).ToList();
            families.Select(o => o.Fare.Family!.Name).ShouldBe(["Saver", "Flexi", "Refundable Plus"]);
            families.Select(o => o.TotalPrice.Amount).Distinct().Count().ShouldBe(3);
            families.Select(o => o.Fare.Conditions.Refund).ShouldBe([FareAllowance.NotAllowed, FareAllowance.AllowedWithFee, FareAllowance.Free]);
            families.Select(o => o.Fare.Baggage!.CheckedBags).ShouldBe([0, 1, 2]);
            families.Select(o => o.Fare.Meal).ShouldBe([FareInclusion.ForAFee, FareInclusion.Included, FareInclusion.Included]);
        }
    }

    [Fact]
    public async Task Each_familys_penalties_run_from_booking_to_departure_and_revalidation_keeps_them()
    {
        foreach (var offer in await SearchOffers(OneWay()))
        {
            foreach (var kind in Enum.GetValues<FarePenaltyKind>())
            {
                var periods = offer.Fare.Penalties.Where(p => p.Kind == kind).ToList();
                periods.ShouldNotBeEmpty();
                periods[^1].UntilHoursBeforeDeparture.ShouldBeNull(); // what applies to the end is always stated
                var limits = periods.SkipLast(1).Select(p => p.UntilHoursBeforeDeparture!.Value).ToList();
                limits.ShouldBe(limits.OrderDescending());
                periods.ShouldAllBe(p => (p.Allowance == FareAllowance.AllowedWithFee) == (p.Fee != null));
            }

            var revalidated = (await Provider.RevalidateAsync(offer.Reference, TestContext.Current.CancellationToken)).Value;
            revalidated.Fare.Penalties.ShouldBe(offer.Fare.Penalties);
            revalidated.Fare.Family.ShouldBe(offer.Fare.Family);
        }
    }

    [Fact]
    public async Task The_fare_calendar_states_the_price_a_search_on_that_date_finds()
    {
        var criteria = OneWay();
        var dates = Enumerable.Range(0, 3).Select(criteria.DepartureDate.AddDays).ToList();

        var calendar = (await Provider.SearchDateFaresAsync(criteria, dates, TestContext.Current.CancellationToken)).Value;

        calendar.Select(d => d.DepartureDate).ShouldBe(dates);
        foreach (var date in calendar)
        {
            var sameSearch = new FlightSearchCriteria(criteria.Origin, criteria.Destination, date.DepartureDate, null, criteria.Passengers, criteria.Cabin);
            (await SearchOffers(sameSearch)).Min(o => o.TotalPrice.Amount).ShouldBe(date.Lowest!.TotalPrice.Amount);
        }

        calendar.Select(d => d.Lowest!.TotalPrice.Amount).Distinct().Count().ShouldBeGreaterThan(1);
    }

    [Theory]
    [InlineData("Saver", 0.0, 0.0)]
    [InlineData("Flexi", 0.8, 0.5)]
    [InlineData("Refundable Plus", 1.0, 1.0)]
    public async Task A_cancellation_after_the_issue_day_costs_what_the_booked_fare_stated(string family, double early, double late)
    {
        var clock = new FakeTimeProvider(_now);
        var provider = Create(MockFlightScenario.Success.ToString(), clock: clock);
        var booked = await BookAndTicket(provider, family);
        var request = new FlightCancellationDetails(booked.ClientReference, booked.Booking);

        clock.Advance(TimeSpan.FromDays(2));
        var weeksBefore = await provider.QuoteCancellationAsync(request, TestContext.Current.CancellationToken);
        clock.SetUtcNow(new DateTimeOffset(_now.UtcDateTime.Date.AddDays(30).AddHours(-3), TimeSpan.Zero)); // the evening before the morning flight
        var hoursBefore = await provider.QuoteCancellationAsync(request, TestContext.Current.CancellationToken);

        weeksBefore.Value.SupplierRefund!.Value.Amount.ShouldBe(booked.TotalPrice.Amount * (decimal)early, 0.01m);
        hoursBefore.Value.SupplierRefund!.Value.Amount.ShouldBe(booked.TotalPrice.Amount * (decimal)late, 0.01m);
    }

    [Fact]
    public async Task Infants_pay_a_tenth_of_the_seat_fare_and_the_breakdown_adds_up_to_the_total()
    {
        var criteria = new FlightSearchCriteria(new AirportCode("LHR"), new AirportCode("JFK"), new DateOnly(2027, 2, 14), null, new PassengerMix(2, 1, 1), CabinClass.Economy);

        var offer = (await SearchOffers(criteria))[0];

        var fares = offer.Fare.PriceBreakdown!.Passengers.ToDictionary(p => p.Type);
        var seat = fares[PassengerType.Adult].BaseFare + fares[PassengerType.Adult].TaxesAndFees;
        (fares[PassengerType.Adult].Count, fares[PassengerType.Child].Count, fares[PassengerType.Infant].Count).ShouldBe((2, 1, 1));
        (fares[PassengerType.Infant].BaseFare + fares[PassengerType.Infant].TaxesAndFees).Amount.ShouldBe(seat.Amount * 0.1m);
        offer.Fare.PriceBreakdown.Total.ShouldBe(offer.TotalPrice);
    }

    [Theory]
    [InlineData(MockRevalidationScenarios.OfferExpiredDestination, ProviderErrorKind.OfferExpired)]
    [InlineData(MockRevalidationScenarios.SoldOutDestination, ProviderErrorKind.SoldOut)]
    public async Task F02_and_F03_destinations_are_no_longer_bookable(string destination, ProviderErrorKind expected)
    {
        var offer = await SearchTo(destination);

        var result = await Provider.RevalidateAsync(offer.Reference, TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Kind.ShouldBe(expected);
    }

    [Theory]
    [InlineData("other", "mock-0-LHRJFK-20270214--Economy-1A0C0I")]
    [InlineData("mock", "mock-9-LHRJFK-20270214--Economy-1A0C0I")]
    [InlineData("mock", "mock-0-LHRLHR-20270214--Economy-1A0C0I")]
    [InlineData("mock", "mock-0-LHRJFK-20270214--Steerage-1A0C0I")]
    [InlineData("mock", "mock-0-LHRJFK-20270214--Economy-0A0C0I")]
    [InlineData("mock", "mock-0-LHRJFK-20271345--Economy-1A0C0I")] // an impossible date
    public async Task Foreign_or_malformed_references_are_invalid_requests(string providerId, string token)
    {
        var result = await Provider.RevalidateAsync(new ProviderOfferRef(providerId, token), TestContext.Current.CancellationToken);

        result.Error.Kind.ShouldBe(ProviderErrorKind.InvalidRequest);
    }

    [Fact]
    public async Task The_unavailable_scenario_also_fails_revalidation()
    {
        var offer = (await SearchOffers(OneWay()))[0];

        var result = await Create(nameof(MockFlightScenario.Unavailable)).RevalidateAsync(offer.Reference, TestContext.Current.CancellationToken);

        result.Error.Kind.ShouldBe(ProviderErrorKind.Unavailable);
    }

    [Fact]
    public async Task A_booking_is_held_unticketed_until_a_deadline_a_day_away()
    {
        var booked = await Booked();

        booked.TicketingDeadline.ShouldBe(_now.AddHours(24));
        booked.TicketNumbers.ShouldBeNull();
    }

    [Fact]
    public async Task Each_passenger_gets_one_deterministic_ticket_number()
    {
        var booked = await Booked();

        var issued = await Provider.IssueTicketsAsync(Ticketing(booked), TestContext.Current.CancellationToken);

        issued.Value.TicketNumbers.ShouldHaveSingleItem().ShouldMatch("^999[0-9]{10}$");
    }

    [Fact]
    public async Task F16_a_refused_ticketing_is_definitive_and_the_booking_stays_unticketed()
    {
        var booked = await Booked(MockBookingScenarios.TicketingRejectedFamilyName);

        var issued = await Provider.IssueTicketsAsync(Ticketing(booked), TestContext.Current.CancellationToken);

        issued.Error.Kind.ShouldBe(ProviderErrorKind.Rejected);
        (await Lookup(booked)).Ticketing.ShouldBe(TicketingStatus.Pending);
    }

    [Fact]
    public async Task F18_a_timeout_after_ticketing_is_unknown_and_the_lookup_finds_the_tickets()
    {
        var booked = await Booked(MockBookingScenarios.TicketingTimeoutIssuedFamilyName);

        var issued = await Provider.IssueTicketsAsync(Ticketing(booked), TestContext.Current.CancellationToken);

        issued.Error.Kind.ShouldBe(ProviderErrorKind.Unknown);
        var found = await Lookup(booked);
        found.Ticketing.ShouldBe(TicketingStatus.Issued);
        found.TicketNumbers.ShouldNotBeNull().ShouldNotBeEmpty();
    }

    [Fact]
    public async Task F19_a_timeout_without_ticketing_is_unknown_and_the_lookup_shows_no_tickets()
    {
        var booked = await Booked(MockBookingScenarios.TicketingTimeoutNotIssuedFamilyName);

        var issued = await Provider.IssueTicketsAsync(Ticketing(booked), TestContext.Current.CancellationToken);

        issued.Error.Kind.ShouldBe(ProviderErrorKind.Unknown);
        (await Lookup(booked)).Ticketing.ShouldBe(TicketingStatus.Pending);
    }

    [Fact]
    public async Task F45_a_cancellation_timeout_is_unknown_but_the_lookup_finds_the_booking_cancelled()
    {
        var booked = await Booked(MockBookingScenarios.CancelTimeoutFamilyName);
        var request = new FlightCancellationDetails(booked.ClientReference, booked.Booking);

        var first = await Provider.CancelBookingAsync(request, TestContext.Current.CancellationToken);
        var lookup = await Lookup(booked);
        var second = await Provider.CancelBookingAsync(request, TestContext.Current.CancellationToken);

        first.Error.Kind.ShouldBe(ProviderErrorKind.Unknown);
        lookup.State.ShouldBe(FlightBookingState.Cancelled);
        second.Value.Kind.ShouldBe(FlightCancellationKind.BookingCancelled);
    }

    [Fact]
    public async Task Tickets_are_voided_with_a_full_refund_the_same_day_and_refunded_by_the_supplier_later()
    {
        var clock = new FakeTimeProvider(_now);
        var provider = Create(MockFlightScenario.Success.ToString(), clock: clock);
        var sameDay = await BookAndTicket(provider);
        var later = await BookAndTicket(provider);
        clock.Advance(TimeSpan.FromDays(1));

        var voided = await provider.CancelBookingAsync(new FlightCancellationDetails(sameDay.ClientReference, sameDay.Booking), TestContext.Current.CancellationToken);
        var refunded = await provider.CancelBookingAsync(new FlightCancellationDetails(later.ClientReference, later.Booking), TestContext.Current.CancellationToken);

        // The first was cancelled a day later too: void is only on the issue day.
        voided.Value.Kind.ShouldBe(FlightCancellationKind.TicketsRefunded);
        refunded.Value.Kind.ShouldBe(FlightCancellationKind.TicketsRefunded);
        // ADR 0037: refunded after the issue day less the Flexi fare's 20% penalty (test data), at the TND's three decimals.
        refunded.Value.SupplierRefund.ShouldBe(later.TotalPrice with { Amount = Math.Round(later.TotalPrice.Amount * 0.8m, 3) });

        var today = await BookAndTicket(provider);
        var voidedToday = await provider.CancelBookingAsync(new FlightCancellationDetails(today.ClientReference, today.Booking), TestContext.Current.CancellationToken);
        voidedToday.Value.Kind.ShouldBe(FlightCancellationKind.TicketsVoided);
        voidedToday.Value.SupplierRefund.ShouldBe(today.TotalPrice);
    }

    [Fact]
    public async Task The_quote_states_what_the_cancellation_then_does_and_changes_nothing()
    {
        var clock = new FakeTimeProvider(_now);
        var provider = Create(MockFlightScenario.Success.ToString(), clock: clock);
        var ticketed = await BookAndTicket(provider);
        var request = new FlightCancellationDetails(ticketed.ClientReference, ticketed.Booking);

        var sameDay = await provider.QuoteCancellationAsync(request, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromDays(1));
        var nextDay = await provider.QuoteCancellationAsync(request, TestContext.Current.CancellationToken);
        var lookupBefore = (await provider.RetrieveBookingAsync(ticketed.ClientReference, TestContext.Current.CancellationToken)).Value.Booking!;
        var cancelled = await provider.CancelBookingAsync(request, TestContext.Current.CancellationToken);
        var lookupAfter = (await provider.RetrieveBookingAsync(ticketed.ClientReference, TestContext.Current.CancellationToken)).Value.Booking!;

        (sameDay.Value.Kind, sameDay.Value.SupplierRefund).ShouldBe((FlightCancellationKind.TicketsVoided, (Money?)ticketed.TotalPrice));
        lookupBefore.State.ShouldBe(FlightBookingState.Active); // a quote is a read
        (nextDay.Value.Kind, nextDay.Value.SupplierRefund).ShouldBe((cancelled.Value.Kind, cancelled.Value.SupplierRefund));
        lookupAfter.Cancellation.ShouldBe(cancelled.Value); // a lookup reports what the cancellation did
        (await provider.QuoteCancellationAsync(request, TestContext.Current.CancellationToken)).Error.Kind.ShouldBe(ProviderErrorKind.InvalidRequest);
    }

    [Fact]
    public async Task An_unticketed_booking_is_quoted_and_cancelled_with_no_refund_stated()
    {
        var booked = await Booked();
        var request = new FlightCancellationDetails(booked.ClientReference, booked.Booking);

        var quote = await Provider.QuoteCancellationAsync(request, TestContext.Current.CancellationToken);

        (quote.Value.Kind, quote.Value.SupplierRefund).ShouldBe((FlightCancellationKind.BookingCancelled, (Money?)null));
    }

    [Fact]
    public async Task F46_a_refused_cancellation_is_definitive_and_the_booking_stands()
    {
        var booked = await Booked(MockBookingScenarios.CancelRefusedFamilyName);

        var cancelled = await Provider.CancelBookingAsync(new FlightCancellationDetails(booked.ClientReference, booked.Booking), TestContext.Current.CancellationToken);

        cancelled.Error.Kind.ShouldBe(ProviderErrorKind.Rejected);
        (await Lookup(booked)).State.ShouldBe(FlightBookingState.Active);
    }

    [Fact]
    public async Task F47_a_ticketed_cancellation_can_state_no_refund()
    {
        var booked = await Booked(MockBookingScenarios.CancelRefundUnstatedFamilyName);
        (await Provider.IssueTicketsAsync(Ticketing(booked), TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
        var request = new FlightCancellationDetails(booked.ClientReference, booked.Booking);

        var quote = await Provider.QuoteCancellationAsync(request, TestContext.Current.CancellationToken);
        var cancelled = await Provider.CancelBookingAsync(request, TestContext.Current.CancellationToken);

        (quote.Value.Kind, quote.Value.SupplierRefund).ShouldBe((FlightCancellationKind.TicketsRefunded, (Money?)null));
        (cancelled.Value.Kind, cancelled.Value.SupplierRefund).ShouldBe((FlightCancellationKind.TicketsRefunded, (Money?)null));
    }

    private async Task<FlightBookingConfirmation> Lookup(FlightBookingConfirmation booked) =>
        (await Provider.RetrieveBookingAsync(booked.ClientReference, TestContext.Current.CancellationToken)).Value.Booking.ShouldNotBeNull();

    private static async Task<FlightBookingConfirmation> BookAndTicket(IFlightProvider provider, string family = "Flexi")
    {
        var criteria = new FlightSearchCriteria(new AirportCode("LHR"), new AirportCode("JFK"), DateOnly.FromDateTime(_now.UtcDateTime).AddDays(30), null, new PassengerMix(1), CabinClass.Economy);
        var offer = (await provider.SearchAsync(criteria, TestContext.Current.CancellationToken)).Value.Offers.First(o => o.Fare.Family!.Name == family);
        var current = (await provider.RevalidateAsync(offer.Reference, TestContext.Current.CancellationToken)).Value;
        var booked = (await provider.BookAsync(
            new FlightBookingDetails(NewReference(), current.Reference, current.TotalPrice, [Passenger(PassengerType.Adult, "Traveller")]), TestContext.Current.CancellationToken)).Value;
        (await provider.IssueTicketsAsync(Ticketing(booked), TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
        return booked;
    }

    [Fact]
    public async Task A_rejected_booking_is_definitive_and_nothing_is_booked()
    {
        var (request, _) = await BookableOffer(MockBookingScenarios.RejectedFamilyName);

        var booked = await Provider.BookAsync(request, TestContext.Current.CancellationToken);

        booked.Error.Kind.ShouldBe(ProviderErrorKind.Rejected);
        (await Provider.RetrieveBookingAsync(request.ClientReference, TestContext.Current.CancellationToken)).Value.Found.ShouldBeFalse();
    }

    [Fact]
    public async Task A_timeout_after_booking_is_unknown_and_the_lookup_finds_the_booking()
    {
        var (request, _) = await BookableOffer(MockBookingScenarios.TimeoutBookedFamilyName);

        var booked = await Provider.BookAsync(request, TestContext.Current.CancellationToken);
        var lookup = await Provider.RetrieveBookingAsync(request.ClientReference, TestContext.Current.CancellationToken);

        booked.Error.Kind.ShouldBe(ProviderErrorKind.Unknown);
        lookup.Value.Booking.ShouldNotBeNull().ClientReference.ShouldBe(request.ClientReference);
    }

    [Fact]
    public async Task A_timeout_without_booking_is_unknown_and_the_lookup_finds_nothing()
    {
        var (request, _) = await BookableOffer(MockBookingScenarios.TimeoutNotBookedFamilyName);

        var booked = await Provider.BookAsync(request, TestContext.Current.CancellationToken);
        var lookup = await Provider.RetrieveBookingAsync(request.ClientReference, TestContext.Current.CancellationToken);

        booked.Error.Kind.ShouldBe(ProviderErrorKind.Unknown);
        lookup.Value.Found.ShouldBeFalse();
    }

    [Fact]
    public async Task The_same_reference_always_gets_the_same_locator()
    {
        var reference = new ClientReference("order-item-1");
        var (request, _) = await BookableOffer();

        var first = await Provider.BookAsync(request with { ClientReference = reference }, TestContext.Current.CancellationToken);
        var other = await Create(MockFlightScenario.Success.ToString()).BookAsync(request with { ClientReference = reference }, TestContext.Current.CancellationToken);

        first.Value.Booking.Value.ShouldMatch("^[A-Z2-9]{6}$");
        other.Value.Booking.ShouldBe(first.Value.Booking);
    }

    [Theory]
    [InlineData(MockRevalidationScenarios.SoldOutDestination, ProviderErrorKind.SoldOut)]
    [InlineData(MockRevalidationScenarios.OfferExpiredDestination, ProviderErrorKind.OfferExpired)]
    public async Task Sold_out_and_expired_offers_are_not_booked(string destination, ProviderErrorKind expected)
    {
        var offer = await SearchTo(destination);
        var request = new FlightBookingDetails(NewReference(), offer.Reference, offer.TotalPrice,
            [Passenger(PassengerType.Adult, "One"), Passenger(PassengerType.Adult, "Two"), Passenger(PassengerType.Infant, "Three")]);

        var booked = await Provider.BookAsync(request, TestContext.Current.CancellationToken);

        booked.Error.Kind.ShouldBe(expected);
    }

    [Fact]
    public async Task The_unavailable_scenario_books_nothing_and_cannot_look_up()
    {
        var (request, _) = await BookableOffer();
        var unavailable = Create(nameof(MockFlightScenario.Unavailable));

        (await unavailable.BookAsync(request, TestContext.Current.CancellationToken)).Error.Kind.ShouldBe(ProviderErrorKind.Unavailable);
        (await unavailable.RetrieveBookingAsync(request.ClientReference, TestContext.Current.CancellationToken)).Error.Kind.ShouldBe(ProviderErrorKind.Unavailable);
    }

    [Fact]
    public void Passengers_never_print_their_names() =>
        Passenger(PassengerType.Child, "Private").ToString().ShouldNotContain("Private");

    // An allow-list: production-like names that are not exactly "Production" are refused too.
    [Theory]
    [InlineData("Production")]
    [InlineData("Prod")]
    [InlineData("Production-EU")]
    public void The_mock_runs_only_in_development_or_staging(string environment) =>
        Should.Throw<OptionsValidationException>(() => Create(MockFlightScenario.Success.ToString(), environment))
            .Message.ShouldContain("only runs in Development or Staging");

    [Fact]
    public void The_mock_runs_in_staging() =>
        Should.NotThrow(() => Create(MockFlightScenario.Success.ToString(), Environments.Staging));

    [Fact]
    public void Undefined_scenarios_are_rejected() =>
        Should.Throw<OptionsValidationException>(() => Create("42"))
            .Message.ShouldContain("not a defined scenario");

    // Built through the public registration with configuration, as a host would. Resolving the provider reads the
    // options, which runs the same validation that ValidateOnStart runs at host startup.
    private async Task<FlightOffer> SearchTo(string destination)
    {
        var criteria = new FlightSearchCriteria(new AirportCode("LHR"), new AirportCode(destination), DateOnly.FromDateTime(_now.UtcDateTime).AddDays(30), null, new PassengerMix(2, 0, 1), CabinClass.Business);
        return (await SearchOffers(criteria))[2];
    }

    private static IFlightProvider Create(string scenario, string environment = "Development", TimeProvider? clock = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new($"{MockFlightProviderOptions.SectionName}:Scenario", scenario)])
            .Build();
        var services = new ServiceCollection()
            .AddSingleton(clock ?? new FakeTimeProvider(_now))
            .AddSingleton<IHostEnvironment>(new HostingEnvironment { EnvironmentName = environment })
            .AddMockFlightProvider(configuration)
            .BuildServiceProvider();
        _ = services.GetRequiredService<IOptions<MockFlightProviderOptions>>().Value;
        return services.GetRequiredService<IFlightProvider>();
    }

    private static string Describe(FlightOffer offer) =>
        $"{offer.Reference} {offer.TotalPrice} {offer.ExpiresAt:O} " +
        string.Join(" | ", offer.Slices.SelectMany(s => s.Segments).Select(s => $"{s.FlightNumber} {s.Origin}-{s.Destination} {s.DepartureLocal:O}"));
}
