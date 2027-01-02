using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;

namespace TravelBooking.Modules.Flights.Ports;

/// <summary>
/// The flight supplier port (ADR 0004). Implemented by Integrations.Flights.* adapters, which map supplier models to
/// these types (ADR 0014). Operations are added story by story.
/// The port is not frozen until it has been validated against two real supplier shapes (Q6).
/// </summary>
public interface IFlightProvider
{
    /// <summary>Stable provider identifier, recorded on every offer reference.</summary>
    string Id { get; }

    /// <summary>
    /// What this provider supports, how far its adapter has got, and which operations it implements (Q6). The core
    /// never calls an operation that is not implemented, and never runs an adapter below ProductionReady in Production.
    /// </summary>
    FlightProviderCapabilities Capabilities => FlightProviderCapabilities.NotDeclared;

    /// <summary>
    /// Searches for offers. An idempotent read, so it may be retried on transient failures. No offers is a valid
    /// result (no availability). Supplier failures are returned as a <see cref="ProviderError"/>, never thrown.
    /// </summary>
    Task<Result<FlightSearchResult, ProviderError>> SearchAsync(FlightSearchCriteria criteria, CancellationToken cancellationToken);

    /// <summary>
    /// The lowest offer on each of these departure dates, everything else as in <paramref name="criteria"/> (ADR 0056): a
    /// supplier's fare calendar, in ONE supplier call, never one search per date. An idempotent read. A date without a fare
    /// is left out. Shown as an indication only: choosing a date runs a full search.
    /// Called only when the provider lists <see cref="ProviderOperation.SearchDateFares"/> as implemented.
    /// </summary>
    Task<Result<IReadOnlyList<FlightDateFare>, ProviderError>> SearchDateFaresAsync(
        FlightSearchCriteria criteria, IReadOnlyList<DateOnly> departureDates, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"Provider {Id} has no fare calendar.");

    /// <summary>
    /// Revalidates a previously returned offer by its opaque reference: the offer as the supplier prices it NOW, with
    /// its current expiry. An idempotent read, so it may be retried on transient failures. The price may differ from
    /// the one searched; the core decides what a difference means and never passes it on silently (booking rules).
    /// No longer bookable is <see cref="ProviderErrorKind.OfferExpired"/> or <see cref="ProviderErrorKind.SoldOut"/>;
    /// a reference the provider does not recognise is <see cref="ProviderErrorKind.InvalidRequest"/>.
    /// The returned <see cref="FlightOffer.Reference"/> replaces the one revalidated for every later operation (a
    /// supplier may issue a new priced offer); the itinerary is expected to be unchanged.
    /// </summary>
    Task<Result<FlightOffer, ProviderError>> RevalidateAsync(ProviderOfferRef offer, CancellationToken cancellationToken);

    /// <summary>
    /// What can be added to this offer (ADR 0061): seat maps, meals, extra bags and insurance, with the supplier's prices in
    /// the offer's currency. An idempotent read. What the supplier does not sell is left out.
    /// Called only when the provider lists <see cref="ProviderOperation.ListAddOns"/> as implemented.
    /// </summary>
    Task<Result<FlightAddOns, ProviderError>> ListAddOnsAsync(ProviderOfferRef offer, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"Provider {Id} offers no add-ons.");

    /// <summary>
    /// Books the offer under OUR <see cref="FlightBookingDetails.ClientReference"/>. A WRITE: never retried blindly
    /// (booking rules). Adapters MUST guarantee at most one booking per client reference: by the supplier's own
    /// idempotency where it has it, otherwise by looking the reference up before booking. A repeat returns the existing
    /// booking (whatever the new details) or an error, never a second booking.
    /// Failures are RETURNED, never thrown; the core treats any exception from a started write as an unknown outcome.
    /// <see cref="ProviderErrorKind.Unknown"/> is a timeout or ambiguous response (the booking MAY exist: reconcile with
    /// <see cref="RetrieveBookingAsync"/>, never resubmit). Unavailable, RateLimited and AuthFailure are also treated
    /// as unknown on this write. Only <see cref="ProviderErrorKind.Rejected"/>,
    /// <see cref="ProviderErrorKind.PriceChanged"/>, <see cref="ProviderErrorKind.SoldOut"/>,
    /// <see cref="ProviderErrorKind.OfferExpired"/> and <see cref="ProviderErrorKind.InvalidRequest"/> mean the
    /// supplier definitely did not book.
    /// </summary>
    Task<Result<FlightBookingConfirmation, ProviderError>> BookAsync(FlightBookingDetails details, CancellationToken cancellationToken);

    /// <summary>
    /// Looks a booking up by OUR reference: mandatory for reconciliation (provider-integration.md). An idempotent read.
    /// "Not found" is a success without a booking; an error means the answer is still unknown. "Not found" can lag a
    /// supplier's writes: each adapter's ADR records that consistency window, and reconciliation waits it out.
    /// </summary>
    Task<Result<FlightBookingLookup, ProviderError>> RetrieveBookingAsync(ClientReference clientReference, CancellationToken cancellationToken);

    /// <summary>
    /// Issues the tickets for a booking made under OUR reference (ADR 0036). A WRITE: never retried blindly. Adapters
    /// MUST guarantee at most one issue per booking: a repeat on a ticketed booking returns the tickets already issued.
    /// An adapter whose supplier tickets at booking implements this as that lookup. Only
    /// <see cref="ProviderErrorKind.Rejected"/>, <see cref="ProviderErrorKind.InvalidRequest"/> and
    /// <see cref="ProviderErrorKind.PriceChanged"/> mean the tickets were definitely not issued; anything else, and any
    /// exception, is unknown: settled by <see cref="RetrieveBookingAsync"/>, never by issuing again.
    /// Called only when the provider lists <see cref="ProviderOperation.IssueTickets"/> as implemented.
    /// </summary>
    Task<Result<FlightTicketingConfirmation, ProviderError>> IssueTicketsAsync(FlightTicketingDetails request, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"Provider {Id} does not issue tickets.");

    /// <summary>
    /// What cancelling the booking made under OUR reference would do now, and what the supplier would refund (ADR 0037).
    /// A READ that changes nothing, so it may be retried; it binds nobody, and the core never uses it as a refund amount.
    /// Called only when the provider lists <see cref="ProviderOperation.QuoteCancellation"/> as implemented.
    /// </summary>
    Task<Result<FlightCancellationQuote, ProviderError>> QuoteCancellationAsync(FlightCancellationDetails request, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"Provider {Id} does not quote cancellations.");

    /// <summary>
    /// Cancels a booking made under OUR reference, voiding or refunding its tickets as the supplier's rules allow
    /// (ADR 0036). A WRITE that MUST be idempotent by our reference: a repeat returns the same cancellation. Only
    /// <see cref="ProviderErrorKind.Rejected"/> and <see cref="ProviderErrorKind.InvalidRequest"/> mean it was
    /// definitely not cancelled; anything else is unknown, settled by <see cref="RetrieveBookingAsync"/>.
    /// Called only when the provider lists <see cref="ProviderOperation.CancelBooking"/> as implemented.
    /// </summary>
    Task<Result<FlightCancellationConfirmation, ProviderError>> CancelBookingAsync(FlightCancellationDetails request, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"Provider {Id} does not cancel bookings.");
}

public sealed record FlightDateFare(DateOnly DepartureDate, FlightOffer Lowest);

/// <summary>A search result. A wrapper, so that search-level data (partial results, paging) can be added without a port break.</summary>
public sealed record FlightSearchResult(IReadOnlyList<FlightOffer> Offers);
