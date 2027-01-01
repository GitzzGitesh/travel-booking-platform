using TravelBooking.BuildingBlocks;

namespace TravelBooking.Modules.Flights.Ports;

/// <summary>
/// OUR stable reference for one supplier booking (ADR 0005: the order item id). It is sent to the supplier as its
/// client reference / idempotency token, and is the key for finding the booking again after an unknown outcome.
/// </summary>
public readonly record struct ClientReference
{
    public const int MaxLength = 64;

    public ClientReference(string value)
    {
        if (!IsValid(value))
        {
            throw new ArgumentException($"A client reference is 1 to {MaxLength} letters, digits or hyphens.", nameof(value));
        }

        Value = value;
    }

    public string Value { get; }

    public static bool IsValid(string? value) =>
        value is { Length: > 0 and <= MaxLength } && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    public override string ToString() => Value;
}

public enum PassengerType
{
    Adult,
    Child,
    Infant,
}

public enum PassengerGender
{
    Female,
    Male,
}

public enum TravelDocumentType
{
    Passport,
    IdentityCard,
}

/// <summary>A travel document for a supplier that requires one (Q9). Sensitive personal data: <see cref="ToString"/> withholds it.</summary>
public sealed record FlightPassengerDocument(TravelDocumentType Type, string Number, string IssuingCountry, string Nationality, DateOnly ExpiryDate)
{
    public override string ToString() => $"{Type} document";
}

/// <param name="Airline">The programme's airline (IATA code).</param>
public sealed record FlightFrequentFlyer(string Airline, string Number)
{
    public override string ToString() => $"{Airline} frequent flyer";
}

/// <summary>The booker's contact for the supplier (Q9). Personal data: <see cref="ToString"/> withholds it.</summary>
public sealed record FlightBookingContact(string Email, string Phone)
{
    public override string ToString() => "Booking contact";
}

/// <summary>Whether the supplier has issued the tickets for a booking.</summary>
public enum TicketingStatus
{
    Pending,
    Issued,
}

/// <summary>
/// A named traveller for a booking. Names are personal data (security rules): <see cref="ToString"/> never includes
/// them, so a passenger logged by mistake is redacted. Gender and a travel document are given when the core has them
/// (Q9); an adapter whose supplier needs them refuses a passenger without them (InvalidRequest), before anything is booked.
/// </summary>
public sealed record FlightPassenger
{
    public const int MaxNameLength = 60;

    public FlightPassenger(
        PassengerType type, string givenName, string familyName, DateOnly? dateOfBirth = null, PassengerGender? gender = null, FlightPassengerDocument? document = null)
    {
        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "Undefined passenger type.");
        }

        Type = type;
        GivenName = RequireName(givenName, nameof(givenName));
        FamilyName = RequireName(familyName, nameof(familyName));
        DateOfBirth = dateOfBirth;
        Gender = gender;
        Document = document;
    }

    public PassengerType Type { get; }

    public string GivenName { get; }

    public string FamilyName { get; }

    public DateOnly? DateOfBirth { get; }

    public PassengerGender? Gender { get; }

    public FlightPassengerDocument? Document { get; }

    /// <summary>
    /// The passenger's loyalty membership, when given (ADR 0057). Never a reason to refuse a booking: an adapter whose
    /// supplier does not take it books without it.
    /// </summary>
    public FlightFrequentFlyer? FrequentFlyer { get; init; }

    public override string ToString() => $"{Type} passenger";

    private static string RequireName(string name, string parameter) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= MaxNameLength
            ? name
            : throw new ArgumentException($"A passenger name is 1 to {MaxNameLength} characters.", parameter);
}

/// <summary>
/// Books a revalidated offer. <see cref="ExpectedTotalPrice"/> is the price the customer agreed to: a supplier price
/// that differs must not be booked (<c>PriceChanged</c>). Passengers match the searched passenger mix.
/// </summary>
public sealed record FlightBookingDetails(
    ClientReference ClientReference,
    ProviderOfferRef Offer,
    Money ExpectedTotalPrice,
    IReadOnlyList<FlightPassenger> Passengers,
    FlightBookingContact? Contact = null);

/// <summary>The supplier's own booking locator (a PNR or order id): opaque to the core, stored verbatim.</summary>
public sealed record ProviderBookingRef(string ProviderId, string Value);

/// <summary>Whether a booking still stands at the supplier.</summary>
public enum FlightBookingState
{
    Active,
    Cancelled,
}

/// <summary>A booking that exists at the supplier, found by booking or by looking it up with our reference.</summary>
/// <param name="Ticketing">Whether the supplier has issued the tickets; Pending unless it says so.</param>
/// <param name="TicketNumbers">The issued ticket numbers, once <see cref="Ticketing"/> is Issued.</param>
/// <param name="TicketingDeadline">When the supplier lets the unticketed booking lapse, when it says.</param>
/// <param name="State">Cancelled once the supplier has cancelled it (after <see cref="IFlightProvider.CancelBookingAsync"/>).</param>
public sealed record FlightBookingConfirmation(
    ClientReference ClientReference,
    ProviderBookingRef Booking,
    Money TotalPrice,
    TicketingStatus Ticketing = TicketingStatus.Pending,
    IReadOnlyList<string>? TicketNumbers = null,
    DateTimeOffset? TicketingDeadline = null,
    FlightBookingState State = FlightBookingState.Active)
{
    /// <summary>What the supplier's cancellation did, when <see cref="State"/> is Cancelled and the supplier says (ADR 0037).</summary>
    public FlightCancellationConfirmation? Cancellation { get; init; }
}

/// <summary>
/// Issues the tickets for a booking. <see cref="MaximumTotalPrice"/> is the price the customer agreed to: the supplier
/// tickets at the booking's own price only if it is not above it (a booking accepted by staff may be cheaper, ADR 0025),
/// and refuses otherwise (PriceChanged). We are never charged more than the customer is.
/// </summary>
public sealed record FlightTicketingDetails(ClientReference ClientReference, ProviderBookingRef Booking, Money MaximumTotalPrice);

/// <summary>Tickets issued for a booking: one number per ticketed passenger.</summary>
public sealed record FlightTicketingConfirmation(ClientReference ClientReference, ProviderBookingRef Booking, IReadOnlyList<string> TicketNumbers);

/// <summary>Cancels a booking made under our reference.</summary>
public sealed record FlightCancellationDetails(ClientReference ClientReference, ProviderBookingRef Booking);

/// <summary>What a cancellation did at the supplier.</summary>
public enum FlightCancellationKind
{
    /// <summary>An unticketed booking was cancelled: nothing was charged by the supplier.</summary>
    BookingCancelled,

    /// <summary>Issued tickets were voided (inside the void window): the supplier refunds them in full.</summary>
    TicketsVoided,

    /// <summary>Issued tickets were refunded under the fare rules: <see cref="FlightCancellationConfirmation.SupplierRefund"/> when the supplier says.</summary>
    TicketsRefunded,
}

/// <param name="SupplierRefund">What the supplier refunds, when it says; null when it does not (ADR 0037: staff then record it
/// from the supplier's statement). Null for <see cref="FlightCancellationKind.BookingCancelled"/>: the supplier charged nothing.</param>
public sealed record FlightCancellationConfirmation(ClientReference ClientReference, ProviderBookingRef Booking, FlightCancellationKind Kind, Money? SupplierRefund);

/// <summary>A cancellation quote (ADR 0037): what cancelling now would do, and what the supplier would refund when it says. Binds nobody.</summary>
public sealed record FlightCancellationQuote(FlightCancellationKind Kind, Money? SupplierRefund);

/// <summary>A lookup by our reference: <see cref="Booking"/> is null when the supplier has definitely no such booking.</summary>
public sealed record FlightBookingLookup(FlightBookingConfirmation? Booking)
{
    public bool Found => Booking is not null;
}
