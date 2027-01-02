using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PdfSharp.Pdf.IO;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Customers.Contracts;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Hotels.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Orders.Infrastructure.Documents;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>
/// The travel documents (ADR 0053; F-142, F-143): one page per confirmed booking, local times with their zones, no price on a
/// voucher, and never a birth date, contact or document. And asking for them again (F-139, F-140): once per key, three a day.
/// </summary>
public sealed class TripDocumentTests
{
    private static readonly DateTimeOffset _now = OrderTests.Now.AddMinutes(5);
    private static readonly TransitionContext _system = new(_now, "system", "trace-d");

    private readonly FakeStore _orders = new();
    private readonly Facts _facts = new();
    private readonly CapturingRenderer _renderer = new();
    private readonly FakeResends _resends = new();
    private readonly FakeTimeProvider _clock = new(_now);

    // ---------- What is documented ----------

    [Fact]
    public async Task A_ticketed_flight_has_a_page_with_its_reference_tickets_local_times_and_price()
    {
        var order = Ticketed();

        (await Query().RenderOwnedAsync(order.Id, order.CustomerId, Ct)).Outcome.ShouldBe(TripDocumentOutcome.Rendered);

        var page = _renderer.Last.Pages.ShouldHaveSingleItem();
        (page.Title, page.Reference).ShouldBe(("E-ticket itinerary", "ABC234"));
        page.Travellers.ShouldBe(["Ada Lovelace", "Zoé Şahin-Łuk (child)"]);
        page.Segments.Select(s => s.Flight).ShouldBe(["Tunisair TU712", "ZZ99"]); // F-135: the number alone for an unknown airline
        page.Segments[0].Departure.ShouldBe("Tue 12 Jan 2027 08:05 (Africa/Tunis)");
        page.Segments[0].Arrival.ShouldBe("Tue 12 Jan 2027 10:30 (Europe/Paris)"); // each at its own airport, never converted
        page.Segments[1].Departure.ShouldBe("Wed 13 Jan 2027 06:10 (local time)");
        Fact(page, "E-ticket numbers").ShouldBe("9990000000001");
        Fact(page, "Cabin").ShouldBe("Premium economy");
        Fact(page, "Total").ShouldEndWith(order.Items[0].AgreedPrice.Currency.Value);
        page.Note.ShouldContain("e-ticket record is the authoritative record");
    }

    [Fact]
    public async Task The_receipt_names_the_company_only_when_the_customer_gave_one()
    {
        var order = Ticketed();
        await Query().RenderOwnedAsync(order.Id, order.CustomerId, Ct);
        _renderer.Last.Pages[0].Facts.ShouldNotContain(f => f.Label == "Billed to");

        _facts.Invoice = new OrderInvoiceDetails("Ada Ltd", "GB123456789", "1 Test Street", null);
        await Query().RenderOwnedAsync(order.Id, order.CustomerId, Ct);

        var page = _renderer.Last.Pages.ShouldHaveSingleItem();
        (Fact(page, "Billed to"), Fact(page, "Customer tax number")).ShouldBe(("Ada Ltd, 1 Test Street", "GB123456789"));
        _facts.Invoice.ToString().ShouldNotContain("Ada"); // never in a log
    }

    [Fact]
    public void F143_a_voucher_shows_the_stay_and_never_a_price()
    {
        var order = Order.CreateForHotel(
            "cust-1", "key-h", Guid.NewGuid(), ItemPrice.WithoutCharges(OrderTests.Price), OrderTests.Now.AddMinutes(30), null, _system,
            new TravellerNeeds(1, 0, 0, false, new DateOnly(2027, 4, 13)), new CancellationTerms(true, new DateTimeOffset(2027, 4, 1, 22, 30, 0, TimeSpan.Zero), 77.25m));

        var page = TripDocumentModelBuilder.Voucher(Booked(order, "HTL-9").Items[0], _stay, [new OrderTravellerName(TravellerType.Adult, "Ada", "Lovelace")]);

        (page.Title, page.Reference, page.TravellersLabel).ShouldBe(("Hotel voucher", "HTL-9", "Guest"));
        Fact(page, "Check-in").ShouldBe("Saturday 10 April 2027");
        Fact(page, "Board").ShouldBe("Breakfast included");
        // 22:30 UTC is already the next day in Paris: the property's own zone, labelled.
        Fact(page, "Cancellation").ShouldBe("Free cancellation before 2 April 2027, 00:30 (Europe/Paris); a charge applies after that");
        var everything = string.Join("|", page.Facts.Select(f => $"{f.Label} {f.Value}").Append(page.Note));
        everything.ShouldNotContain("77");
        everything.ShouldNotContain(OrderTests.Price.Currency.Value);
    }

    [Fact]
    public async Task F142_only_confirmed_bookings_are_documented()
    {
        var awaiting = Awaiting();
        (await Query().RenderOwnedAsync(awaiting.Id, awaiting.CustomerId, Ct)).ShouldBe((TripDocumentOutcome.NoDocuments, null));

        var held = Held(); // booked, but its tickets are not issued yet
        (await Query().RenderOwnedAsync(held.Id, held.CustomerId, Ct)).Outcome.ShouldBe(TripDocumentOutcome.NoDocuments);

        var cancelling = Ticketed();
        cancelling.RequestSupplierCancellation(cancelling.Items[0].Id, _now.AddMinutes(6), "Cancellation sent to the supplier", _system).IsSuccess.ShouldBeTrue();
        (await Query().RenderOwnedAsync(cancelling.Id, cancelling.CustomerId, Ct)).Outcome.ShouldBe(TripDocumentOutcome.NoDocuments);
        _renderer.Rendered.ShouldBeEmpty();
    }

    [Fact]
    public async Task F142_anonymised_travellers_or_unreadable_flights_make_no_document()
    {
        var order = Ticketed();
        _facts.Names = null;
        (await Query().RenderOwnedAsync(order.Id, order.CustomerId, Ct)).ShouldBe((TripDocumentOutcome.Unavailable, null));
        (await Query().RenderAsync(order.Id, Ct)).ShouldBeNull();

        _facts.Names = Facts.TwoTravellers;
        _facts.Itinerary = null;
        (await Query().RenderOwnedAsync(order.Id, order.CustomerId, Ct)).Outcome.ShouldBe(TripDocumentOutcome.Unavailable);
    }

    [Fact]
    public async Task F141_another_customers_order_is_not_found()
    {
        var order = Ticketed();

        (await Query().RenderOwnedAsync(order.Id, "someone-else", Ct)).ShouldBe((TripDocumentOutcome.NotFound, null));
        (await Resend(order, customer: "someone-else")).Outcome.ShouldBe(TripDocumentResendOutcome.NotFound);
        _renderer.Rendered.ShouldBeEmpty();
        _resends.Stored.ShouldBeEmpty();
    }

    [Fact]
    public void A_document_never_prints_its_names_or_content()
    {
        new TripDocument("a.pdf", [1, 2, 3]).ToString().ShouldContain("[3 bytes]");
        new OrderTravellerName(TravellerType.Adult, "Ada", "Lovelace").ToString().ShouldNotContain("Lovelace");
        new TripDocumentModel(Guid.NewGuid(), _now, [], ["Issuer"]).ToString().ShouldContain("Pages = 0");
    }

    // ---------- The PDF ----------

    [Fact]
    public void The_pdf_is_valid_with_one_a4_page_per_booking_and_the_clocks_creation_date()
    {
        var bytes = new MigraDocTripDocumentRenderer().Render(Sample(pages: 2));

        using var pdf = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
        pdf.PageCount.ShouldBe(2);
        (Math.Round(pdf.Pages[0].Width.Point), Math.Round(pdf.Pages[0].Height.Point)).ShouldBe((595, 842));
        pdf.Info.Title.ShouldBe("Travel documents"); // no name or reference in the file's properties
        pdf.Info.CreationDate.ToUniversalTime().ShouldBe(_now.UtcDateTime, TimeSpan.FromSeconds(1));
        System.Text.Encoding.Latin1.GetString(bytes).ShouldContain("Figtree"); // embedded, never a font of the host
    }

    [Fact]
    public async Task Documents_render_in_parallel()
    {
        var sizes = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => new MigraDocTripDocumentRenderer().Render(Sample(pages: 1)).Length, Ct)));

        sizes.ShouldAllBe(size => size > 1000);
    }

    // ---------- Asking for them again ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("with space")]
    [InlineData("clé")]
    public async Task An_invalid_key_is_refused(string? key) =>
        (await Resend(Ticketed(), key)).Outcome.ShouldBe(TripDocumentResendOutcome.Invalid);

    [Fact]
    public async Task F139_a_replayed_key_is_one_request_and_one_event_and_the_same_key_for_another_order_is_refused()
    {
        var order = Ticketed();

        var first = await Resend(order, "key-1");
        var replay = await Resend(order, "key-1");

        first.Outcome.ShouldBe(TripDocumentResendOutcome.Done);
        (replay.Outcome, replay.Request!.Id).ShouldBe((TripDocumentResendOutcome.Replayed, first.Request!.Id));
        (await Resend(Ticketed(), "key-1")).Outcome.ShouldBe(TripDocumentResendOutcome.IdempotencyConflict);
        var requested = _orders.Published.OfType<TripDocumentsResendRequested>().ShouldHaveSingleItem();
        (requested.OrderId, requested.RequestId, requested.RequestedBy).ShouldBe((order.Id, first.Request.Id, TripDocumentsRequestedBy.Customer));
        requested.BookingReferences.ShouldBe(["ABC234"]);
    }

    [Fact]
    public async Task F140_the_fourth_request_in_24_hours_is_refused_and_writes_nothing_until_a_day_has_passed()
    {
        var order = Ticketed();
        foreach (var key in new[] { "k1", "k2", "k3" })
        {
            (await Resend(order, key)).Outcome.ShouldBe(TripDocumentResendOutcome.Done);
        }

        (await Resend(order, "k4")).Outcome.ShouldBe(TripDocumentResendOutcome.LimitReached);
        (await Resend(order, "k2")).Outcome.ShouldBe(TripDocumentResendOutcome.Replayed); // a retry is never counted or refused
        _resends.Stored.Count.ShouldBe(3);
        _orders.Published.OfType<TripDocumentsResendRequested>().Count().ShouldBe(3);

        _clock.Advance(TimeSpan.FromHours(24));
        (await Resend(order, "k4")).Outcome.ShouldBe(TripDocumentResendOutcome.Done);
        _resends.Stored.Select(r => r.Sequence).ShouldBe([1, 2, 3, 4]);
    }

    [Fact]
    public async Task An_order_without_a_confirmed_booking_has_nothing_to_resend()
    {
        (await Resend(Awaiting())).Outcome.ShouldBe(TripDocumentResendOutcome.NoDocuments);
        _orders.Published.ShouldBeEmpty();
    }

    // ---------- Helpers ----------

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Fact(TripPage page, string label) => page.Facts.Single(f => f.Label == label).Value;

    private Order Awaiting()
    {
        var order = OrderTests.NewOrder();
        _orders.Orders.Add(order);
        return order;
    }

    private static Order Booked(Order order, string reference = "ABC234")
    {
        order.StartBooking(Guid.NewGuid().ToString(), _system).IsSuccess.ShouldBeTrue();
        order.Confirm(order.Items[0].Id, "mock", reference, _system, order.Items[0].Product is OrderProduct.Hotel ? null : TicketingStatus.Pending).IsSuccess.ShouldBeTrue();
        return order;
    }

    private Order Held() => Booked(Awaiting());

    private Order Ticketed()
    {
        var order = Held();
        order.StartTicketing(order.Items[0].Id, _system).IsSuccess.ShouldBeTrue();
        order.Fulfil(order.Items[0].Id, ["9990000000001"], _system).IsSuccess.ShouldBeTrue();
        return order;
    }

    private TripDocumentQuery Query() => new(
        _orders, _facts, _facts, _facts, _facts, _renderer,
        Options.Create(new TripDocumentsOptions { Issuer = new() { LegalName = "Test Issuer", Address = "1 Test Street", Email = "issuer@example.com" } }), _clock);

    private Task<(TripDocumentResendOutcome Outcome, TripDocumentResendRequest? Request)> Resend(Order order, string? key = "key-1", string? customer = null) =>
        new TripDocumentResendHandler(_orders, _resends, _clock).RequestAsync(order.Id, customer ?? order.CustomerId, key, "trace-d", Ct);

    private static TripDocumentModel Sample(int pages)
    {
        var page = new TripPage(
            "E-ticket itinerary", "Booking reference", "ABC234", "Travellers", ["Zoé Şahin-Łuk", "Ada Lovelace (child)"],
            [new("Tunisair TU712", "TUN", "Tue 12 Jan 2027 08:05 (Africa/Tunis)", "CDG", "Tue 12 Jan 2027 10:30 (Europe/Paris)")],
            [new("E-ticket numbers", "9990000000001"), new("Total", "270.000 TND")],
            "Times are local at each airport. The airline's e-ticket record is the authoritative record.");
        return new TripDocumentModel(Guid.NewGuid(), _now, [.. Enumerable.Repeat(page, pages)], ["Test Issuer", "1 Test Street", "issuer@example.com"]);
    }

    private static readonly HotelStay _stay = new(
        "Harbour View Hotel", "1 Quay Street, Paris", "PAR", "FR", 4, "Europe/Paris", new DateOnly(2027, 4, 10), new DateOnly(2027, 4, 13), 3, "Double room",
        "Breakfast", new HotelCancellationTerms(true, null, null), true);

    private sealed class CapturingRenderer : ITripDocumentRenderer
    {
        public List<TripDocumentModel> Rendered { get; } = [];

        public TripDocumentModel Last => Rendered[^1];

        public byte[] Render(TripDocumentModel document)
        {
            Rendered.Add(document);
            return [1];
        }
    }

    private sealed class FakeResends : ITripDocumentResendStore
    {
        public List<TripDocumentResendRequest> Stored { get; } = [];

        public void Add(TripDocumentResendRequest request) => Stored.Add(request);

        public Task<TripDocumentResendRequest?> FindByKeyAsync(string customerId, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.FromResult(Stored.SingleOrDefault(r => r.CustomerId == customerId && r.IdempotencyKey == idempotencyKey));

        public Task<(int Recent, int LastSequence)> CountAsync(Guid orderId, DateTimeOffset since, CancellationToken cancellationToken)
        {
            var mine = Stored.Where(r => r.OrderId == orderId).ToList();
            return Task.FromResult((mine.Count(r => r.RequestedAt > since), mine.Count == 0 ? 0 : mine.Max(r => r.Sequence)));
        }
    }

    private sealed class Facts : IFlightItineraries, IHotelStays, IOrderTravellerNames, IOrderInvoiceDetails
    {
        public OrderInvoiceDetails? Invoice { get; set; }

        public Task<OrderInvoiceDetails?> FindAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Invoice);

        public static readonly IReadOnlyList<OrderTravellerName> TwoTravellers =
            [new(TravellerType.Adult, "Ada", "Lovelace"), new(TravellerType.Child, "Zoé", "Şahin-Łuk")];

        public IReadOnlyList<OrderTravellerName>? Names { get; set; } = TwoTravellers;

        public FlightItinerary? Itinerary { get; set; } = new(
            [
                new([new("TU", "TU712", "TUN", "CDG", new DateTime(2027, 1, 12, 8, 5, 0), new DateTime(2027, 1, 12, 10, 30, 0), "Africa/Tunis", "Europe/Paris", "Tunisair")]),
                new([new("ZZ", "ZZ99", "CDG", "TUN", new DateTime(2027, 1, 13, 6, 10, 0), new DateTime(2027, 1, 13, 8, 0, 0), null, null)]),
            ],
            "PremiumEconomy", 1, 1, 0);

        public Task<IReadOnlyDictionary<Guid, FlightItinerary>> GetItinerariesAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<FlightItinerary?> GetItineraryAsync(Guid selectedOfferId, CancellationToken cancellationToken) => Task.FromResult(Itinerary);

        public Task<IReadOnlyDictionary<Guid, HotelStay>> GetStaysAsync(IReadOnlyCollection<Guid> selectedOfferIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<HotelStay?> GetStayAsync(Guid selectedOfferId, CancellationToken cancellationToken) => Task.FromResult<HotelStay?>(_stay);

        public Task<IReadOnlyList<OrderTravellerName>?> GetNamesAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Names);
    }
}
