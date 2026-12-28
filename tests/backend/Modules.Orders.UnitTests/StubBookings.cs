using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Flights.Contracts;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>The Flights booking contract, scripted: every booking and lookup is recorded, and answers as told.</summary>
internal sealed class StubBookings : IFlightBookings
{
    // Booked already ticketed (ADR 0036): fulfilled and chargeable in the booking's own save.
    public FlightBookingResult Next { get; set; } = new(FlightBookingStatus.Booked, "mock", "LOC123", FlightTicketingStatus.Issued, TicketNumbers: ["9990000000001"]);

    public FlightBookingResult NextLookup { get; set; } = new(FlightBookingStatus.Unknown, "mock");

    public List<FlightBookingRequest> Booked { get; } = [];

    public List<string> LookedUp { get; } = [];

    /// <summary>The price each lookup was asked to check the booking against (ADR 0038: the supplier's net price).</summary>
    public List<Money> LookupPrices { get; } = [];

    /// <summary>The most each ticketing request let the supplier ticket for (ADR 0038: its net price).</summary>
    public List<Money> TicketingPrices { get; } = [];

    public bool LookupThrows { get; set; }

    /// <summary>Runs while a lookup is in flight (for example, the item concluded not booked by another request meanwhile).</summary>
    public Action? DuringLookup { get; set; }

    public Task<FlightBookingResult> BookAsync(FlightBookingRequest request, CancellationToken cancellationToken)
    {
        Booked.Add(request);
        return Task.FromResult(Next);
    }

    /// <summary>The answer to a ticketing request (ADR 0036); each request is recorded by our reference.</summary>
    public FlightTicketingResult NextTicketing { get; set; } = new(FlightTicketingOutcome.Issued, ["9990000000001"]);

    public bool TicketingThrows { get; set; }

    /// <summary>Runs while the ticketing call is in flight (for example, the Worker concluding failure meanwhile).</summary>
    public Action? DuringTicketing { get; set; }

    public List<string> Ticketed { get; } = [];

    public FlightCancellationResult NextCancellation { get; set; } = new(FlightCancellationOutcome.Cancelled, "BookingCancelled", null, null);

    public List<string> Cancelled { get; } = [];

    public Task<FlightTicketingResult> IssueTicketsAsync(IssueFlightTicketsRequest request, CancellationToken cancellationToken)
    {
        Ticketed.Add(request.ClientReference);
        TicketingPrices.Add(request.AgreedPrice);
        DuringTicketing?.Invoke();
        return TicketingThrows ? throw new HttpRequestException("supplier down") : Task.FromResult(NextTicketing);
    }

    /// <summary>Runs while the cancellation call is in flight (for example, a concurrent change to the order).</summary>
    public Action? DuringCancellation { get; set; }

    public bool CancellationThrows { get; set; }

    public Task<FlightCancellationResult> CancelAsync(CancelFlightBookingRequest request, CancellationToken cancellationToken)
    {
        Cancelled.Add(request.ClientReference);
        DuringCancellation?.Invoke();
        return CancellationThrows ? throw new HttpRequestException("supplier down") : Task.FromResult(NextCancellation);
    }

    /// <summary>The answer to a cancellation quote (ADR 0037).</summary>
    public FlightCancellationQuoteResult NextQuote { get; set; } = new(FlightCancellationQuoteOutcome.Quoted, "TicketsVoided", null);

    public List<string> Quoted { get; } = [];

    public Task<FlightCancellationQuoteResult> QuoteCancellationAsync(CancelFlightBookingRequest request, CancellationToken cancellationToken)
    {
        Quoted.Add(request.ClientReference);
        return Task.FromResult(NextQuote);
    }

    public Task<FlightBookingResult> ReconcileAsync(Guid selectedOfferId, string customerId, string clientReference, Money agreedPrice, CancellationToken cancellationToken)
    {
        LookedUp.Add(clientReference);
        LookupPrices.Add(agreedPrice);
        DuringLookup?.Invoke();
        return LookupThrows ? throw new HttpRequestException("supplier down") : Task.FromResult(NextLookup);
    }
}
