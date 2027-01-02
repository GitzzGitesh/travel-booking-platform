using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Hotels.Contracts;
using TravelBooking.Modules.Notifications.Application;
using TravelBooking.Modules.Notifications.Domain;
using TravelBooking.Modules.Orders.Contracts;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// The e-ticket confirmation (CUS-16, NTF-03; F-72): a ticketed flight's confirmation lists its flights in local times at
/// each airport (labelled with their zones, never converted) and its ticket numbers. It is never lost: an itinerary that
/// cannot be read, or values too long to store, keep the ticket numbers and the booking reference, with an alert.
/// </summary>
public sealed class FlightTicketNoticeTests
{
    private static readonly Guid _orderId = Guid.NewGuid();
    private static readonly Guid _selection = Guid.NewGuid();
    private static readonly DateTimeOffset _now = new(2027, 1, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly string[] _tickets = ["9990000000001", "9990000000002"];

    private readonly Notices _store = new();
    private readonly StubItineraries _itineraries = new();
    private readonly AlertLog _log = new();

    [Fact]
    public async Task F72_itinerary_unreadable_still_sends_tickets_and_alerts()
    {
        _itineraries.Throws = true;

        await Handler().HandleAsync(Settled(), TestContext.Current.CancellationToken);
        _itineraries.Throws = false; // and a selection that is not found
        await Handler().HandleAsync(Settled(), TestContext.Current.CancellationToken);

        foreach (var notice in _store.Added)
        {
            var flight = BookingNoticeValues.FromJson(notice.Values).Flights.ShouldNotBeNull().ShouldHaveSingleItem();
            flight.Segments.ShouldBeEmpty();
            flight.TicketNumbers.ShouldBe(_tickets);
            var text = NoticeTemplates.Render(notice.Kind, notice.Culture, BookingNoticeValues.FromJson(notice.Values)).TextBody;
            text.ShouldContain("Booking reference: ABC234");
            text.ShouldContain("E-ticket numbers: 9990000000001, 9990000000002");
        }

        _store.Added.Count.ShouldBe(2);
        _log.Alerts.ShouldBe(["ItineraryUnreadable", "ItineraryUnreadable"]); // one alert each, never two for one item
    }

    [Fact]
    public async Task F72_oversized_values_drop_segments_keep_tickets()
    {
        // A long multi-city itinerary: its segments would not fit in the stored values.
        _itineraries.Itinerary = new FlightItinerary(
            [.. Enumerable.Range(0, 30).Select(_ => new FlightItineraryLeg([Segment("Africa/Tunis", "Europe/Paris")]))], "Economy", 1, 0, 0);

        await Handler().HandleAsync(Settled(), TestContext.Current.CancellationToken);

        var notice = _store.Added.ShouldHaveSingleItem();
        notice.Values.Length.ShouldBeLessThanOrEqualTo(Notification.MaxValuesLength);
        var flight = BookingNoticeValues.FromJson(notice.Values).Flights.ShouldNotBeNull().ShouldHaveSingleItem();
        flight.Segments.ShouldBeEmpty();
        flight.TicketNumbers.ShouldBe(_tickets);
        _log.Alerts.ShouldBe(["ItineraryUnreadable"]);
    }

    [Fact]
    public async Task The_confirmation_renders_flights_in_local_times_with_their_zones_and_the_ticket_numbers()
    {
        _itineraries.Itinerary = new FlightItinerary(
            [new FlightItineraryLeg([Segment("Africa/Tunis", "Europe/Paris")]), new FlightItineraryLeg([Segment(null, null, overnight: true)])], "PremiumEconomy", 1, 0, 0);

        await Handler().HandleAsync(Settled(), TestContext.Current.CancellationToken);

        var notice = _store.Added.ShouldHaveSingleItem();
        notice.TemplateVersion.ShouldBe(4);
        var text = NoticeTemplates.Render(notice.Kind, notice.Culture, BookingNoticeValues.FromJson(notice.Values)).TextBody;
        text.ShouldContain("Flight: TU712 TUN to CDG, Tue 12 Jan 2027 08:05 (Africa/Tunis), arrives 10:30 (Europe/Paris)");
        text.ShouldContain("Flight: TU712 TUN to CDG, Tue 12 Jan 2027 08:05 (local time), arrives Wed 13 Jan 2027 06:10 (local time)"); // never converted
        text.ShouldContain("Cabin: Premium economy");
        text.ShouldContain("E-ticket numbers: 9990000000001, 9990000000002");
        text.ShouldContain("Charged: 270 XTS");
        _log.Alerts.ShouldBeEmpty();

        NoticeTemplates.Render(NoticeTemplates.BookingCancelled, "en", BookingNoticeValues.FromJson(notice.Values)).TextBody
            .ShouldNotContain("E-ticket"); // only confirmations carry the e-ticket
    }

    [Fact]
    public async Task The_airline_name_comes_before_the_flight_number_and_an_unknown_airline_keeps_its_code()
    {
        _itineraries.Itinerary = new FlightItinerary(
            [new FlightItineraryLeg([Segment("Africa/Tunis", "Europe/Paris") with { MarketingCarrierName = "Tunisair" }]), new FlightItineraryLeg([Segment(null, null)])],
            "Economy", 1, 0, 0);

        await Handler().HandleAsync(Settled(), TestContext.Current.CancellationToken);

        var text = NoticeTemplates.Render(NoticeTemplates.BookingConfirmed, "en", BookingNoticeValues.FromJson(_store.Added.Single().Values)).TextBody;
        text.ShouldContain("Flight: Tunisair TU712 TUN to CDG, Tue 12 Jan 2027 08:05 (Africa/Tunis)");
        text.ShouldContain("Flight: TU712 TUN to CDG, Tue 12 Jan 2027 08:05 (local time)"); // F-135: the code, never a blank
    }

    [Fact]
    public void F137_version2_values_render_without_airline_names()
    {
        // As a version 2 notice stored them, before airline names existed.
        var stored = $$"""
            {"orderId":"{{_orderId}}","bookingReferences":["ABC234"],"chargedAmount":"270","chargedCurrency":"XTS","stays":null,
             "flights":[{"cabin":"Economy","segments":[{"flightNumber":"TU712","origin":"TUN","destination":"CDG","departureLocal":"2027-01-12T08:05:00",
             "arrivalLocal":"2027-01-12T10:30:00","originZone":"Africa/Tunis","destinationZone":"Europe/Paris"}],"ticketNumbers":["9990000000001"]}]}
            """;

        var text = NoticeTemplates.Render(NoticeTemplates.BookingConfirmed, "en", BookingNoticeValues.FromJson(stored)).TextBody;

        text.ShouldContain("Flight: TU712 TUN to CDG, Tue 12 Jan 2027 08:05 (Africa/Tunis), arrives 10:30 (Europe/Paris)");
        text.ShouldContain("E-ticket numbers: 9990000000001");
    }

    [Fact]
    public void Version1_values_render_unchanged()
    {
        // As a version 1 notice stored them, before flights existed.
        var stored = $$"""{"orderId":"{{_orderId}}","bookingReferences":["ABC234"],"chargedAmount":"270","chargedCurrency":"XTS","stays":null}""";

        var text = NoticeTemplates.Render(NoticeTemplates.BookingConfirmed, "en", BookingNoticeValues.FromJson(stored)).TextBody;

        var nl = Environment.NewLine;
        text.ShouldBe(
            $"Your booking is confirmed. Keep the booking reference for your trip.{nl}{nl}"
            + $"Order: {_orderId}{nl}Booking reference: ABC234{nl}Charged: 270 XTS{nl}{nl}"
            + $"You can download your travel documents from your booking page, under My trips.{nl}{nl}" // version 4's line, for every confirmation
            + "This is an automated message about your order. Your trip details are in your account.");
    }

    [Fact]
    public void Html_values_are_encoded()
    {
        var values = new BookingNoticeValues(_orderId, ["ABC234"], "270", "XTS", null,
            [new FlightNotice("Economy", [new FlightSegmentNotice("<b>TU712</b>", "TUN", "CDG", new DateTime(2027, 1, 12, 8, 5, 0), new DateTime(2027, 1, 12, 10, 30, 0), null, null)],
                ["<script>1</script>"])]);

        var html = NoticeTemplates.Render(NoticeTemplates.BookingConfirmed, "en", values).HtmlBody;

        html.ShouldNotContain("<b>TU712");
        html.ShouldNotContain("<script>");
        html.ShouldContain("&lt;b&gt;TU712");
    }

    [Fact]
    public async Task An_older_flight_item_without_ticket_numbers_still_lists_its_flights()
    {
        _itineraries.Itinerary = new FlightItinerary([new FlightItineraryLeg([Segment("Africa/Tunis", "Europe/Paris")])], "Economy", 1, 0, 0);

        await Handler().HandleAsync(Settled(withTickets: false), TestContext.Current.CancellationToken);

        var text = NoticeTemplates.Render(NoticeTemplates.BookingConfirmed, "en", BookingNoticeValues.FromJson(_store.Added.Single().Values)).TextBody;
        text.ShouldContain("Flight: TU712 TUN to CDG");
        text.ShouldNotContain("E-ticket numbers");
    }

    private OrderBookingSettledHandler Handler() => new(_store, new NoStays(), _itineraries, new FakeTimeProvider(_now), _log);

    private static OrderBookingSettled Settled(bool withTickets = true) =>
        new(Guid.NewGuid(), _now, _orderId, BookingOutcome.Confirmed, ["ABC234"], new Money(270m, new CurrencyCode("XTS")), "c1",
            [new BookedItem("Flight", _selection, "ABC234", TicketNumbers: withTickets ? _tickets : null)]);

    private static FlightItinerarySegment Segment(string? originZone, string? destinationZone, bool overnight = false) => new(
        "TU", "TU712", "TUN", "CDG", new DateTime(2027, 1, 12, 8, 5, 0), overnight ? new DateTime(2027, 1, 13, 6, 10, 0) : new DateTime(2027, 1, 12, 10, 30, 0),
        originZone, destinationZone);

    private sealed class NoStays : IHotelStays
    {
        public Task<IReadOnlyDictionary<Guid, HotelStay>> GetStaysAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<HotelStay?> GetStayAsync(Guid selectedOfferId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class AlertLog : ILogger<OrderBookingSettledHandler>
    {
        public List<string> Alerts { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                Alerts.Add(eventId.Name ?? string.Empty);
            }
        }
    }

    private sealed class Notices : INotificationStore
    {
        public List<Notification> Added { get; } = [];

        public Task<bool> TryAddAsync(Notification notification, CancellationToken cancellationToken)
        {
            Added.Add(notification);
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<Guid>> FindDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Notification?> FindAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

/// <summary>Flights' itineraries as Notifications reads them: the one a test sets (none by default), or a failure.</summary>
internal sealed class StubItineraries : IFlightItineraries
{
    public FlightItinerary? Itinerary { get; set; }

    public bool Throws { get; set; }

    public Task<IReadOnlyDictionary<Guid, FlightItinerary>> GetItinerariesAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<FlightItinerary?> GetItineraryAsync(Guid selectedOfferId, CancellationToken cancellationToken) =>
        Throws ? throw new TimeoutException("database") : Task.FromResult(Itinerary);
}
