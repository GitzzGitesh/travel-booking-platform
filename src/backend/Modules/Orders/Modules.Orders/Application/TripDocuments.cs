using System.Globalization;
using Microsoft.Extensions.Options;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Customers.Contracts;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Hotels.Contracts;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Application;

/// <summary>
/// <c>Orders:TripDocuments</c> (ADR 0053): who issues the documents, printed on every page. Not secret. Required outside
/// Development, so no customer ever gets a document without its issuer (the real details are question CQ-5).
/// </summary>
internal sealed class TripDocumentsOptions
{
    public const string SectionName = "Orders:TripDocuments";

    public TripDocumentIssuer Issuer { get; set; } = new();
}

internal sealed class TripDocumentIssuer
{
    public string? LegalName { get; set; }

    public string? Address { get; set; }

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public string? LicenceNumber { get; set; }

    public string? IataCode { get; set; }

    /// <summary>The least a customer needs to know who issued the document and how to reach them.</summary>
    public bool IsComplete => !string.IsNullOrWhiteSpace(LegalName) && !string.IsNullOrWhiteSpace(Address) && !string.IsNullOrWhiteSpace(Email);

    /// <summary>The issuer block: one line per fact that is configured.</summary>
    public IReadOnlyList<string> Lines =>
        IsComplete
            ? [.. new[]
            {
                LegalName, Address, Email, Phone,
                string.IsNullOrWhiteSpace(LicenceNumber) ? null : $"Licence {LicenceNumber}",
                string.IsNullOrWhiteSpace(IataCode) ? null : $"IATA {IataCode}",
            }.Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => line!)]
            : ["Test document: the issuer is not configured"]; // Development only (validated at startup)
}

/// <summary>A label and its value, as printed.</summary>
internal sealed record TripFact(string Label, string Value);

/// <summary>A flight's segment, as printed: local times at each airport, never converted (ADR 0010).</summary>
internal sealed record TripSegment(string Flight, string From, string Departure, string To, string Arrival);

/// <summary>One page: one confirmed booking. Its facts are already worded; the renderer only lays them out.</summary>
internal sealed record TripPage(
    string Title, string ReferenceLabel, string Reference, string TravellersLabel, IReadOnlyList<string> Travellers, IReadOnlyList<TripSegment> Segments, IReadOnlyList<TripFact> Facts, string Note);

/// <summary>The whole document (ADR 0053). It holds names: never logged.</summary>
internal sealed record TripDocumentModel(Guid OrderId, DateTimeOffset CreatedAt, IReadOnlyList<TripPage> Pages, IReadOnlyList<string> Issuer)
{
    public override string ToString() => $"TripDocumentModel {{ OrderId = {OrderId}, Pages = {Pages.Count} }}";
}

/// <summary>Lays a document out as a PDF; the library stays behind it (ADR 0053).</summary>
internal interface ITripDocumentRenderer
{
    byte[] Render(TripDocumentModel document);
}

internal enum TripDocumentOutcome
{
    Rendered,

    /// <summary>No such order for this customer.</summary>
    NotFound,

    /// <summary>Nothing of the order is a confirmed booking now.</summary>
    NoDocuments,

    /// <summary>The booking stands, but its facts or travellers cannot be read (for example, anonymised).</summary>
    Unavailable,
}

/// <summary>
/// The PDF of an order's confirmed bookings (ADR 0053), from what is booked now: read through the product modules' query
/// contracts, rendered in memory and never stored.
/// </summary>
internal sealed class TripDocumentQuery(
    IOrderStore orders, IFlightItineraries flights, IHotelStays hotels, IOrderTravellerNames travellers, IOrderInvoiceDetails invoices, ITripDocumentRenderer renderer,
    IOptions<TripDocumentsOptions> options, TimeProvider timeProvider) : ITripDocuments
{
    public async Task<TripDocument?> RenderAsync(Guid orderId, CancellationToken cancellationToken) =>
        await orders.FindAsync(orderId, cancellationToken) is { } order ? (await RenderAsync(order, cancellationToken)).Document : null;

    /// <summary>The customer's own order only: another customer's is not found (no IDOR).</summary>
    public async Task<(TripDocumentOutcome Outcome, TripDocument? Document)> RenderOwnedAsync(Guid orderId, string customerId, CancellationToken cancellationToken) =>
        await orders.FindOwnedAsync(orderId, customerId, cancellationToken) is { } order
            ? await RenderAsync(order, cancellationToken)
            : (TripDocumentOutcome.NotFound, null);

    private async Task<(TripDocumentOutcome Outcome, TripDocument? Document)> RenderAsync(Order order, CancellationToken cancellationToken)
    {
        var items = TripDocumentModelBuilder.DocumentedItems(order);
        if (items.Count == 0)
        {
            return (TripDocumentOutcome.NoDocuments, null);
        }

        if (await travellers.GetNamesAsync(order.Id, cancellationToken) is not { Count: > 0 } names)
        {
            return (TripDocumentOutcome.Unavailable, null);
        }

        var invoice = await invoices.FindAsync(order.Id, cancellationToken);
        var pages = new List<TripPage>();
        foreach (var item in items)
        {
            TripPage? page = null;
            if (item.Product is OrderProduct.Hotel)
            {
                page = await hotels.GetStayAsync(item.SelectedOfferId, cancellationToken) is { } stay ? TripDocumentModelBuilder.Voucher(item, stay, names) : null;
            }
            else if (await flights.GetItineraryAsync(item.SelectedOfferId, cancellationToken) is { } itinerary)
            {
                page = TripDocumentModelBuilder.Ticket(item, itinerary, names, invoice);
            }

            if (page is null)
            {
                return (TripDocumentOutcome.Unavailable, null); // never a document that silently misses a booking
            }

            pages.Add(page);
        }

        var model = new TripDocumentModel(order.Id, timeProvider.GetUtcNow(), pages, options.Value.Issuer.Lines);
        return (TripDocumentOutcome.Rendered, new TripDocument($"ahlan-trips-{order.Id.ToString("N")[..8]}.pdf", renderer.Render(model)));
    }
}

/// <summary>
/// What each page says (ADR 0053, F-142, F-143). Only bookings that stand now; never a birth date, gender, document, contact
/// or supplier price; and never a price on a hotel voucher, which the traveller hands to the property.
/// </summary>
internal static class TripDocumentModelBuilder
{
    private const string _dayTime = "ddd d MMM yyyy HH:mm";
    private const string _day = "dddd d MMMM yyyy";
    private static readonly CultureInfo _culture = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>Confirmed stays and ticketed flights. Not one being cancelled, in review, or found after its hold was released (ADR 0040).</summary>
    public static IReadOnlyList<OrderItem> DocumentedItems(Order order) =>
        [.. order.Items.Where(i => i is { IsChargeable: true, BookedAfterReleaseAt: null, SupplierLocator: not null })];

    public static TripPage Ticket(OrderItem item, FlightItinerary itinerary, IReadOnlyList<OrderTravellerName> names, OrderInvoiceDetails? invoice = null)
    {
        var facts = new List<TripFact>();
        if (item.IssuedTicketNumbers.Count > 0)
        {
            facts.Add(new("E-ticket numbers", string.Join(", ", item.IssuedTicketNumbers)));
        }

        facts.Add(new("Cabin", itinerary.Cabin is "PremiumEconomy" ? "Premium economy" : itinerary.Cabin));
        facts.Add(new("Fare", Amount(item.Price.Fare)));
        facts.Add(new("Service fee", Amount(item.Price.ServiceFee)));
        if (item.PromoCode is { } promoCode)
        {
            facts.Add(new($"Discount ({promoCode})", $"-{Amount(item.Price.Discount)}"));
        }

        facts.Add(new("Total", Amount(item.Price.Total)));
        if (invoice is not null)
        {
            // Who the receipt is made out to (ADR 0057). Not a tax invoice: only the issuer's own accounting makes one.
            facts.Add(new("Billed to", string.Join(", ", new[] { invoice.CompanyName, invoice.Address, invoice.Region }.Where(line => !string.IsNullOrEmpty(line)))));
            facts.Add(new("Customer tax number", invoice.TaxId));
        }

        return new TripPage(
            "E-ticket itinerary",
            "Booking reference",
            item.SupplierLocator!,
            names.Count == 1 ? "Traveller" : "Travellers",
            [.. names.Select(Name)],
            [.. itinerary.Legs.SelectMany(leg => leg.Segments).Select(Segment)],
            facts,
            "Times are local at each airport. The airline's e-ticket record is the authoritative record.");
    }

    public static TripPage Voucher(OrderItem item, HotelStay stay, IReadOnlyList<OrderTravellerName> names) => new(
        "Hotel voucher",
        "Booking reference",
        item.SupplierLocator!,
        names.Count == 1 ? "Guest" : "Guests",
        [.. names.Select(Name)],
        [],
        [
            new("Hotel", stay.PropertyName),
            new("Address", stay.AddressLine),
            new("Check-in", stay.CheckIn.ToString(_day, _culture)),
            new("Check-out", stay.CheckOut.ToString(_day, _culture)),
            new("Nights", stay.Nights.ToString(_culture)),
            new("Room", stay.Room),
            new("Board", Board(stay.Board)),
            new("Cancellation", Cancellation(item.CancellationTerms, stay.TimeZone)),
        ],
        "Show this voucher at check-in with a valid passport or identity document.");

    private static string Name(OrderTravellerName name) =>
        $"{name.GivenNames} {name.Surname}" + name.Type switch { TravellerType.Child => " (child)", TravellerType.Infant => " (infant)", _ => string.Empty };

    // F-135: an airline outside the reference data is shown by its flight number (which carries its code), never a blank.
    private static TripSegment Segment(FlightItinerarySegment s) => new(
        string.IsNullOrWhiteSpace(s.MarketingCarrierName) ? s.FlightNumber : $"{s.MarketingCarrierName} {s.FlightNumber}",
        s.Origin,
        LocalTime(s.DepartureLocal, s.OriginTimeZone),
        s.Destination,
        LocalTime(s.ArrivalLocal, s.DestinationTimeZone));

    private static string LocalTime(DateTime local, string? zone) => $"{local.ToString(_dayTime, _culture)} ({zone ?? "local time"})";

    // The deadline in the property's own zone, labelled. That a charge applies after it, never how much (no voucher price).
    private static string Cancellation(CancellationTerms? terms, string timeZone)
    {
        if (terms is not { Refundable: true, FreeUntil: { } deadline })
        {
            return "Non-refundable";
        }

        var when = TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? $"{TimeZoneInfo.ConvertTime(deadline, zone).ToString("d MMMM yyyy, HH:mm", _culture)} ({timeZone})"
            : $"{deadline.ToUniversalTime().ToString("d MMMM yyyy, HH:mm", _culture)} (UTC)";
        return $"Free cancellation before {when}; a charge applies after that";
    }

    private static string Board(string board) => board switch
    {
        "RoomOnly" => "Room only",
        "Breakfast" => "Breakfast included",
        "HalfBoard" => "Half board",
        "FullBoard" => "Full board",
        "AllInclusive" => "All inclusive",
        _ => board,
    };

    // At the currency's own minor units (ADR 0010), for example 3 decimals for TND.
    private static string Amount(Money money)
    {
        var rounded = money.RoundToMinorUnits();
        return $"{rounded.Amount.ToString($"N{CurrencyMinorUnits.For(money.Currency)}", _culture)} {money.Currency.Value}";
    }
}
