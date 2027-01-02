using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Flights.Domain;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.UnitTests;

/// <summary>
/// The booking contract Orders calls (ADR 0021): only the customer's own confirmed selection is sent, to the supplier that
/// offered it, under our reference at the agreed price; supplier outcomes arrive in the core's terms only.
/// </summary>
public sealed class FlightBookingsTests
{
    private static readonly Money _agreed = new(270m, new CurrencyCode("XTS"));
    private readonly FakeTimeProvider _clock = new(SelectedOfferStateTests.Now);
    private readonly RecordingProvider _provider = new();

    [Fact]
    public async Task The_customers_confirmed_selection_is_booked_under_our_reference_with_its_travellers_and_contact()
    {
        var selection = Confirmed();
        var itemId = Guid.NewGuid().ToString();

        var result = await Bookings(selection).BookAsync(Request(selection, itemId), TestContext.Current.CancellationToken);

        result.ShouldBe(new FlightBookingResult(FlightBookingStatus.Booked, "stub", "PNR123", FlightTicketingStatus.Issued));
        var sent = _provider.Sent.ShouldHaveSingleItem();
        (sent.ClientReference.Value, sent.Offer, sent.ExpectedTotalPrice).ShouldBe((itemId, new ProviderOfferRef("stub", "stub-token-1"), _agreed));
        var passenger = sent.Passengers.ShouldHaveSingleItem();
        (passenger.FamilyName, passenger.Gender, passenger.Document!.Number).ShouldBe(("Lovelace", PassengerGender.Female, "P1234567"));
        sent.Contact!.Email.ShouldBe("ada@example.com");
        passenger.ToString().ShouldNotContain("Lovelace");
        sent.Contact.ToString().ShouldNotContain("ada@");
    }

    [Fact]
    public async Task Another_customers_or_an_unconfirmed_selection_is_never_sent()
    {
        var selection = Confirmed();
        var unconfirmed = SelectedOfferStateTests.NewSelection();

        var other = await Bookings(selection).BookAsync(Request(selection, "item-1") with { CustomerId = "someone-else" }, TestContext.Current.CancellationToken);
        var notConfirmed = await Bookings(unconfirmed).BookAsync(Request(unconfirmed, "item-2"), TestContext.Current.CancellationToken);

        (other.Status, notConfirmed.Status).ShouldBe((FlightBookingStatus.NotBooked, FlightBookingStatus.NotBooked));
        _provider.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_unknown_supplier_outcome_stays_unknown_and_a_lookup_goes_to_the_selections_supplier_by_our_reference()
    {
        var selection = Confirmed();
        _provider.Book = Result<FlightBookingConfirmation, ProviderError>.Failure(new ProviderError(ProviderErrorKind.Unknown, "timeout"));

        var booked = await Bookings(selection).BookAsync(Request(selection, "item-1"), TestContext.Current.CancellationToken);
        var found = await Bookings(selection).ReconcileAsync(selection.Id, SelectedOfferStateTests.Customer, "item-1", _agreed, TestContext.Current.CancellationToken);

        booked.Status.ShouldBe(FlightBookingStatus.Unknown);
        found.Status.ShouldBe(FlightBookingStatus.NotFound);
        _provider.LookedUp.ShouldBe("item-1");
        _provider.Sent.Count.ShouldBe(1); // a lookup never books
    }

    // ---------- Ticketing and cancellation (ADR 0036) ----------

    [Fact]
    public async Task Tickets_are_issued_for_the_customers_own_booking_under_our_reference_at_the_agreed_price()
    {
        var selection = Confirmed();

        var result = await Bookings(selection).IssueTicketsAsync(Issue(selection, "item-1"), TestContext.Current.CancellationToken);

        (result.Outcome, result.TicketNumbers.ShouldHaveSingleItem()).ShouldBe((FlightTicketingOutcome.Issued, "9990000000001"));
        var sent = _provider.Ticketed.ShouldHaveSingleItem();
        (sent.ClientReference.Value, sent.Booking, sent.MaximumTotalPrice).ShouldBe(("item-1", new ProviderBookingRef("stub", "PNR123"), _agreed));
    }

    [Theory]
    [InlineData("someone-else", "stub", "PNR123", "item-1")]
    [InlineData(SelectedOfferStateTests.Customer, "other-supplier", "PNR123", "item-1")]
    [InlineData(SelectedOfferStateTests.Customer, "stub", " ", "item-1")]
    [InlineData(SelectedOfferStateTests.Customer, "stub", "PNR123", " ")]
    public async Task Ticketing_or_cancelling_anything_but_the_customers_own_booking_is_never_sent(string customer, string providerId, string locator, string reference)
    {
        var selection = Confirmed();
        var bookings = Bookings(selection);

        var issued = await bookings.IssueTicketsAsync(
            Issue(selection, reference) with { CustomerId = customer, ProviderId = providerId, Locator = locator }, TestContext.Current.CancellationToken);
        var cancelled = await bookings.CancelAsync(
            new CancelFlightBookingRequest(selection.Id, customer, reference, providerId, locator), TestContext.Current.CancellationToken);

        (issued.Outcome, cancelled.Outcome).ShouldBe((FlightTicketingOutcome.NotIssued, FlightCancellationOutcome.NotCancelled));
        _provider.Ticketed.ShouldBeEmpty();
        _provider.Cancelled.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(ProviderErrorKind.Rejected, FlightTicketingOutcome.NotIssued)]
    [InlineData(ProviderErrorKind.InvalidRequest, FlightTicketingOutcome.NotIssued)]
    [InlineData(ProviderErrorKind.PriceChanged, FlightTicketingOutcome.NotIssued)]
    [InlineData(ProviderErrorKind.Unknown, FlightTicketingOutcome.Unknown)]
    [InlineData(ProviderErrorKind.Unavailable, FlightTicketingOutcome.Unknown)]
    [InlineData(ProviderErrorKind.RateLimited, FlightTicketingOutcome.Unknown)]
    public async Task Only_a_definitive_supplier_refusal_means_the_tickets_were_not_issued(ProviderErrorKind kind, FlightTicketingOutcome expected)
    {
        var selection = Confirmed();
        _provider.Issue = Result<FlightTicketingConfirmation, ProviderError>.Failure(new ProviderError(kind, "supplier said no"));

        var result = await Bookings(selection).IssueTicketsAsync(Issue(selection, "item-1"), TestContext.Current.CancellationToken);

        result.Outcome.ShouldBe(expected);
        _provider.Ticketed.Count.ShouldBe(1); // one write, never retried
    }

    [Fact]
    public async Task A_ticketing_success_without_tickets_or_for_another_booking_or_a_throw_is_unknown()
    {
        var selection = Confirmed();
        var bookings = Bookings(selection);

        _provider.Issue = Result<FlightTicketingConfirmation, ProviderError>.Success(
            new FlightTicketingConfirmation(new ClientReference("item-1"), new ProviderBookingRef("stub", "PNR123"), []));
        var empty = await bookings.IssueTicketsAsync(Issue(selection, "item-1"), TestContext.Current.CancellationToken);
        _provider.Issue = Result<FlightTicketingConfirmation, ProviderError>.Success(
            new FlightTicketingConfirmation(new ClientReference("item-1"), new ProviderBookingRef("stub", "OTHER9"), ["9990000000001"]));
        var other = await bookings.IssueTicketsAsync(Issue(selection, "item-1"), TestContext.Current.CancellationToken);
        _provider.IssueThrows = true;
        var thrown = await bookings.IssueTicketsAsync(Issue(selection, "item-1"), TestContext.Current.CancellationToken);

        (empty.Outcome, other.Outcome, thrown.Outcome).ShouldBe((FlightTicketingOutcome.Unknown, FlightTicketingOutcome.Unknown, FlightTicketingOutcome.Unknown));
    }

    [Theory]
    [InlineData(null, FlightCancellationOutcome.Cancelled)]
    [InlineData(ProviderErrorKind.Rejected, FlightCancellationOutcome.NotCancelled)]
    [InlineData(ProviderErrorKind.InvalidRequest, FlightCancellationOutcome.NotCancelled)]
    [InlineData(ProviderErrorKind.Unknown, FlightCancellationOutcome.Unknown)]
    [InlineData(ProviderErrorKind.Unavailable, FlightCancellationOutcome.Unknown)]
    public async Task A_cancellation_is_sent_once_and_classified(ProviderErrorKind? kind, FlightCancellationOutcome expected)
    {
        var selection = Confirmed();
        if (kind is { } error)
        {
            _provider.Cancel = Result<FlightCancellationConfirmation, ProviderError>.Failure(new ProviderError(error, "supplier said no"));
        }

        var result = await Bookings(selection).CancelAsync(
            new CancelFlightBookingRequest(selection.Id, SelectedOfferStateTests.Customer, "item-1", "stub", "PNR123"), TestContext.Current.CancellationToken);

        result.Outcome.ShouldBe(expected);
        _provider.Cancelled.ShouldBe(["item-1"]);
        if (expected is FlightCancellationOutcome.Cancelled)
        {
            result.Kind.ShouldBe(nameof(FlightCancellationKind.BookingCancelled));
        }
    }

    [Fact]
    public async Task A_lookup_of_a_cancelled_booking_says_cancelled_and_carries_issued_tickets()
    {
        var selection = Confirmed();
        _provider.Found = new FlightBookingConfirmation(new ClientReference("item-1"), new ProviderBookingRef("stub", "PNR123"), _agreed, TicketingStatus.Issued,
            ["9990000000001"], SelectedOfferStateTests.Now.AddHours(24), FlightBookingState.Cancelled);
        var cancelled = await Bookings(selection).ReconcileAsync(selection.Id, SelectedOfferStateTests.Customer, "item-1", _agreed, TestContext.Current.CancellationToken);

        _provider.Found = _provider.Found with { State = FlightBookingState.Active };
        var active = await Bookings(selection).ReconcileAsync(selection.Id, SelectedOfferStateTests.Customer, "item-1", _agreed, TestContext.Current.CancellationToken);

        cancelled.Status.ShouldBe(FlightBookingStatus.Cancelled);
        active.Status.ShouldBe(FlightBookingStatus.Booked);
        active.TicketNumbers.ShouldBe(["9990000000001"]);
        active.TicketingDeadline.ShouldBe(SelectedOfferStateTests.Now.AddHours(24));
    }

    [Fact]
    public async Task A_cancelled_booking_at_another_price_is_still_reported_cancelled_with_what_the_supplier_refunds()
    {
        var selection = Confirmed();
        _provider.Found = new FlightBookingConfirmation(new ClientReference("item-1"), new ProviderBookingRef("stub", "PNR123"), _agreed with { Amount = 0m },
            TicketingStatus.Issued, ["9990000000001"], null, FlightBookingState.Cancelled)
        {
            Cancellation = new FlightCancellationConfirmation(new ClientReference("item-1"), new ProviderBookingRef("stub", "PNR123"), FlightCancellationKind.TicketsRefunded,
                _agreed with { Amount = 216m }),
        };

        var cancelled = await Bookings(selection).ReconcileAsync(selection.Id, SelectedOfferStateTests.Customer, "item-1", _agreed, TestContext.Current.CancellationToken);
        _provider.Found = _provider.Found with { State = FlightBookingState.Active };
        var live = await Bookings(selection).ReconcileAsync(selection.Id, SelectedOfferStateTests.Customer, "item-1", _agreed, TestContext.Current.CancellationToken);

        (cancelled.Status, cancelled.CancellationKind, cancelled.SupplierRefund).ShouldBe((FlightBookingStatus.Cancelled, "TicketsRefunded", (Money?)(_agreed with { Amount = 216m })));
        live.Status.ShouldBe(FlightBookingStatus.Mismatch); // a live booking at another price is never adopted
    }

    [Fact]
    public async Task A_quote_is_the_suppliers_and_a_failed_or_missing_one_says_so()
    {
        var selection = Confirmed();
        var request = new CancelFlightBookingRequest(selection.Id, SelectedOfferStateTests.Customer, "item-1", "stub", "PNR123");
        _provider.Quote = Result<FlightCancellationQuote, ProviderError>.Success(new FlightCancellationQuote(FlightCancellationKind.TicketsVoided, _agreed));

        var quoted = await Bookings(selection).QuoteCancellationAsync(request, TestContext.Current.CancellationToken);
        _provider.Quote = Result<FlightCancellationQuote, ProviderError>.Failure(new ProviderError(ProviderErrorKind.Unavailable, "down"));
        var failed = await Bookings(selection).QuoteCancellationAsync(request, TestContext.Current.CancellationToken);
        var foreign = await Bookings(selection).QuoteCancellationAsync(request with { CustomerId = "someone-else" }, TestContext.Current.CancellationToken);

        (quoted.Outcome, quoted.Kind, quoted.SupplierRefund).ShouldBe((FlightCancellationQuoteOutcome.Quoted, "TicketsVoided", (Money?)_agreed));
        failed.Outcome.ShouldBe(FlightCancellationQuoteOutcome.Unavailable);
        foreign.Outcome.ShouldBe(FlightCancellationQuoteOutcome.NotQuotable);
        _provider.Quoted.ShouldBe(2);
    }

    private static IssueFlightTicketsRequest Issue(SelectedOffer selection, string itemId) =>
        new(selection.Id, SelectedOfferStateTests.Customer, itemId, "stub", "PNR123", _agreed);

    private static SelectedOffer Confirmed()
    {
        var offer = SelectedOfferStateTests.NewSelection();
        offer.Revalidate(SelectedOfferStateTests.Current(270m), SelectedOfferStateTests.NoCharges, SelectedOfferStateTests.Now);
        return offer;
    }

    private static FlightBookingRequest Request(SelectedOffer selection, string itemId) => new(
        selection.Id,
        SelectedOfferStateTests.Customer,
        itemId,
        _agreed,
        [new FlightBookingPassenger(FlightPassengerKind.Adult, "Ada", "Lovelace", new DateOnly(1990, 12, 10), FlightPassengerGender.Female,
            new FlightBookingDocument(FlightTravelDocumentKind.Passport, "P1234567", "GB", "GB", new DateOnly(2035, 1, 1)))],
        new Contracts.FlightBookingContact("ada@example.com", "+447700900123"));

    private FlightBookings Bookings(SelectedOffer selection) =>
        new(new OneOfferStore(selection), new FlightSupplierBooking(new FlightProviders([_provider]), _clock, NullLogger<FlightSupplierBooking>.Instance),
            new FlightSupplierFulfilment(new FlightProviders([_provider]), NullLogger<FlightSupplierFulfilment>.Instance));

    private sealed class RecordingProvider : IFlightProvider
    {
        public Result<FlightBookingConfirmation, ProviderError>? Book { get; set; }

        public List<FlightBookingDetails> Sent { get; } = [];

        public string? LookedUp { get; private set; }

        public FlightBookingConfirmation? Found { get; set; }

        public Result<FlightTicketingConfirmation, ProviderError>? Issue { get; set; }

        public bool IssueThrows { get; set; }

        public List<FlightTicketingDetails> Ticketed { get; } = [];

        public Result<FlightCancellationConfirmation, ProviderError>? Cancel { get; set; }

        public List<string> Cancelled { get; } = [];

        public Result<FlightCancellationQuote, ProviderError>? Quote { get; set; }

        public int Quoted { get; private set; }

        public Task<Result<FlightCancellationQuote, ProviderError>> QuoteCancellationAsync(FlightCancellationDetails details, CancellationToken cancellationToken)
        {
            Quoted++;
            return Task.FromResult(Quote!);
        }

        public Task<Result<FlightTicketingConfirmation, ProviderError>> IssueTicketsAsync(FlightTicketingDetails details, CancellationToken cancellationToken)
        {
            Ticketed.Add(details);
            return IssueThrows
                ? throw new HttpRequestException("connection reset")
                : Task.FromResult(Issue ?? Result<FlightTicketingConfirmation, ProviderError>.Success(
                    new FlightTicketingConfirmation(details.ClientReference, details.Booking, ["9990000000001"])));
        }

        public Task<Result<FlightCancellationConfirmation, ProviderError>> CancelBookingAsync(FlightCancellationDetails details, CancellationToken cancellationToken)
        {
            Cancelled.Add(details.ClientReference.Value);
            return Task.FromResult(Cancel ?? Result<FlightCancellationConfirmation, ProviderError>.Success(
                new FlightCancellationConfirmation(details.ClientReference, details.Booking, FlightCancellationKind.BookingCancelled, null)));
        }

        public string Id => "stub";

        public FlightProviderCapabilities Capabilities => TestCapabilities.All;

        public Task<Result<FlightSearchResult, ProviderError>> SearchAsync(FlightSearchCriteria criteria, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<FlightOffer, ProviderError>> RevalidateAsync(ProviderOfferRef offer, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<FlightBookingConfirmation, ProviderError>> BookAsync(FlightBookingDetails details, CancellationToken cancellationToken)
        {
            Sent.Add(details);
            return Task.FromResult(Book ?? Result<FlightBookingConfirmation, ProviderError>.Success(
                new FlightBookingConfirmation(details.ClientReference, new ProviderBookingRef(Id, "PNR123"), details.ExpectedTotalPrice, TicketingStatus.Issued)));
        }

        public Task<Result<FlightBookingLookup, ProviderError>> RetrieveBookingAsync(ClientReference clientReference, CancellationToken cancellationToken)
        {
            LookedUp = clientReference.Value;
            return Task.FromResult(Result<FlightBookingLookup, ProviderError>.Success(new FlightBookingLookup(Found)));
        }
    }

    private sealed class OneOfferStore(SelectedOffer offer) : ISelectedOfferStore
    {
        public Task<SelectedOffer?> FindAsync(Guid searchId, Guid offerId, string? customerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> TryAddAsync(SelectedOffer offer, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<SelectedOffer>> FindByIdsAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SelectedOffer?> FindByIdAsync(Guid selectedOfferId, CancellationToken cancellationToken) => Task.FromResult(selectedOfferId == offer.Id ? offer : null);

        public Task<SelectedOffer?> FindForUpdateAsync(Guid selectedOfferId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
