using System.Text;
using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Flights.Contracts;

/// <summary>
/// Books, tickets and cancels a customer's confirmed flight selection with its supplier, for the booking orchestration
/// (ADR 0005, ADR 0021, ADR 0036): the synchronous supplier writes another module may ask of Flights. Exactly one
/// supplier write per call, never retried here; an unknown outcome is settled only by <see cref="ReconcileAsync"/>, a
/// lookup by our reference. Supplier types, tokens and error codes never cross this contract (ADR 0004).
/// </summary>
public interface IFlightBookings
{
    /// <summary>
    /// Books the selection at the agreed price for these passengers, under <see cref="FlightBookingRequest.ClientReference"/>
    /// (the order item id: the supplier's idempotency token wherever it supports one). Call it once per order item; after
    /// anything but Booked or NotBooked, only <see cref="ReconcileAsync"/>.
    /// </summary>
    Task<FlightBookingResult> BookAsync(FlightBookingRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Looks the booking up by our reference (a read, safe to repeat): Booked, NotFound as of now (conclusive only after
    /// the supplier's consistency window), Unknown (the lookup failed), or Mismatch.
    /// </summary>
    Task<FlightBookingResult> ReconcileAsync(Guid selectedOfferId, string customerId, string clientReference, Money agreedPrice, CancellationToken cancellationToken);

    /// <summary>
    /// Issues the tickets for a booked item (ADR 0036). Call it once per item; after Unknown, only
    /// <see cref="ReconcileAsync"/> (which reports the ticket numbers once issued), never again.
    /// </summary>
    Task<FlightTicketingResult> IssueTicketsAsync(IssueFlightTicketsRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Cancels a booked item at the supplier, voiding or refunding its tickets (ADR 0036). Idempotent by our reference;
    /// after Unknown, <see cref="ReconcileAsync"/> reports Cancelled once the supplier has cancelled it.
    /// </summary>
    Task<FlightCancellationResult> CancelAsync(CancelFlightBookingRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// What cancelling the booked item now would do and what the supplier would refund (ADR 0037). A read that changes
    /// nothing and binds nobody: never a refund amount.
    /// </summary>
    Task<FlightCancellationQuoteResult> QuoteCancellationAsync(CancelFlightBookingRequest request, CancellationToken cancellationToken);
}

public enum FlightCancellationQuoteOutcome
{
    Quoted,

    /// <summary>The supplier gives no quote (not supported), or the request was not valid.</summary>
    NotQuotable,

    /// <summary>The quote failed for now (a read: try again later).</summary>
    Unavailable,
}

/// <param name="Kind">What cancelling would do: BookingCancelled, TicketsVoided or TicketsRefunded.</param>
/// <param name="SupplierRefund">What the supplier would refund, when it says (null for BookingCancelled: it charged nothing).</param>
public sealed record FlightCancellationQuoteResult(FlightCancellationQuoteOutcome Outcome, string? Kind = null, Money? SupplierRefund = null);

/// <param name="Locator">The supplier's booking locator from the booking result.</param>
/// <param name="AgreedPrice">The supplier's net price the customer agreed to (ADR 0038: never our total): tickets are never issued above it (ADR 0036).</param>
public sealed record IssueFlightTicketsRequest(
    Guid SelectedOfferId, string CustomerId, string ClientReference, string ProviderId, string Locator, Money AgreedPrice, string? CorrelationId = null);

public enum FlightTicketingOutcome
{
    /// <summary>The supplier issued the tickets: <see cref="FlightTicketingResult.TicketNumbers"/>.</summary>
    Issued,

    /// <summary>The supplier definitely did not issue them.</summary>
    NotIssued,

    /// <summary>Unknown: look the booking up, never issue again.</summary>
    Unknown,
}

/// <param name="Detail">Why nothing was issued (NotIssued), for the timeline: our wording, never the supplier's.</param>
public sealed record FlightTicketingResult(FlightTicketingOutcome Outcome, IReadOnlyList<string> TicketNumbers, string? Detail = null);

public sealed record CancelFlightBookingRequest(
    Guid SelectedOfferId, string CustomerId, string ClientReference, string ProviderId, string Locator, string? CorrelationId = null);

public enum FlightCancellationOutcome
{
    Cancelled,

    /// <summary>The supplier definitely did not cancel, or cannot cancel through its API (staff act at the supplier).</summary>
    NotCancelled,

    /// <summary>Unknown: look the booking up (Cancelled once done), never send blindly again.</summary>
    Unknown,
}

/// <param name="Kind">What the supplier did: BookingCancelled, TicketsVoided or TicketsRefunded.</param>
/// <param name="SupplierRefund">What the supplier refunds, when it says.</param>
public sealed record FlightCancellationResult(FlightCancellationOutcome Outcome, string? Kind = null, Money? SupplierRefund = null, string? Detail = null);

public enum FlightBookingStatus
{
    /// <summary>The supplier holds the booking under our reference, at the agreed price.</summary>
    Booked,

    /// <summary>The supplier definitely did not book (a definitive refusal): nothing to reconcile.</summary>
    NotBooked,

    /// <summary>The outcome is unknown (timeout, ambiguous error, failed lookup): reconcile, never book again.</summary>
    Unknown,

    /// <summary>A lookup found no booking as of now; not conclusive by itself (supplier lookups can lag their writes).</summary>
    NotFound,

    /// <summary>A booking exists but not as agreed (price, reference or supplier): a person decides; never charged.</summary>
    Mismatch,

    /// <summary>The supplier holds the booking under our reference, but cancelled (ADR 0036).</summary>
    Cancelled,
}

/// <summary>Whether the supplier has issued the tickets: Pending until it says so.</summary>
public enum FlightTicketingStatus
{
    Pending,
    Issued,
}

/// <param name="ProviderId">The supplier that holds (or was asked for) the booking.</param>
/// <param name="Locator">The supplier's booking locator (PNR or order id), when there is a booking.</param>
/// <param name="Detail">Why nothing was booked (NotBooked), for the timeline: our wording, never the supplier's.</param>
/// <param name="TicketNumbers">The issued ticket numbers, when <see cref="Ticketing"/> is Issued.</param>
/// <param name="TicketingDeadline">When the supplier lets the unticketed booking lapse, when known.</param>
/// <param name="CancellationKind">For Cancelled, what the supplier's cancellation did, when it says (ADR 0037).</param>
/// <param name="SupplierRefund">For Cancelled, what the supplier refunds, when it says.</param>
public sealed record FlightBookingResult(
    FlightBookingStatus Status,
    string? ProviderId = null,
    string? Locator = null,
    FlightTicketingStatus Ticketing = FlightTicketingStatus.Pending,
    string? Detail = null,
    IReadOnlyList<string>? TicketNumbers = null,
    DateTimeOffset? TicketingDeadline = null,
    string? CancellationKind = null,
    Money? SupplierRefund = null);

public enum FlightPassengerKind
{
    Adult,
    Child,
    Infant,
}

public enum FlightPassengerGender
{
    Female,
    Male,
}

public enum FlightTravelDocumentKind
{
    Passport,
    IdentityCard,
}

/// <summary>A booking request. Personal data: never printed (<see cref="PrintMembers"/>).</summary>
/// <param name="ClientReference">Our reference for this booking: the order item id.</param>
/// <param name="AgreedPrice">The supplier's net price the customer agreed to (ADR 0038: never our total, which adds our markup and fee): a different supplier price is not booked.</param>
public sealed record FlightBookingRequest(
    Guid SelectedOfferId,
    string CustomerId,
    string ClientReference,
    Money AgreedPrice,
    IReadOnlyList<FlightBookingPassenger> Passengers,
    FlightBookingContact Contact,
    string? CorrelationId = null)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"SelectedOfferId = {SelectedOfferId}, ClientReference = {ClientReference}, AgreedPrice = {AgreedPrice}, Passengers = {Passengers.Count}");
        return true;
    }
}

/// <summary>A traveller as the supplier needs them (Q9). Personal data: never printed.</summary>
public sealed record FlightBookingPassenger(
    FlightPassengerKind Kind, string GivenNames, string Surname, DateOnly DateOfBirth, FlightPassengerGender Gender, FlightBookingDocument? Document)
{
    /// <summary>The airline loyalty membership to put on the booking, when the customer gave one (ADR 0057).</summary>
    public FlightBookingFrequentFlyer? FrequentFlyer { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Kind = {Kind}, Document = {(Document is null ? "none" : "[redacted]")}");
        return true;
    }
}

/// <summary>Personal data: never printed.</summary>
public sealed record FlightBookingFrequentFlyer(string Airline, string Number)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Airline = {Airline}");
        return true;
    }
}

/// <summary>A travel document, only when the supplier requires one (Q9). Sensitive personal data: never printed.</summary>
public sealed record FlightBookingDocument(FlightTravelDocumentKind Kind, string Number, string IssuingCountry, string Nationality, DateOnly ExpiryDate)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Kind = {Kind}");
        return true;
    }
}

/// <summary>The booker's contact for the supplier (Q9). Personal data: never printed.</summary>
public sealed record FlightBookingContact(string Email, string Phone)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("[redacted]");
        return true;
    }
}
