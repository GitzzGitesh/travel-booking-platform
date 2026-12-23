using Microsoft.Extensions.Logging;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Flights.Ports;

namespace TravelBooking.Modules.Flights.Application;

/// <summary>What a ticketing or cancellation call established, in the core's terms (ADR 0036).</summary>
internal enum SupplierWriteOutcome
{
    /// <summary>Done at the supplier.</summary>
    Done,

    /// <summary>The supplier definitely did not do it (a definitive refusal).</summary>
    NotDone,

    /// <summary>Unknown (timeout, ambiguous error, exception): settled by a lookup by our reference, never by sending again.</summary>
    Unknown,
}

internal sealed record SupplierTicketing(SupplierWriteOutcome Outcome, IReadOnlyList<string> TicketNumbers);

internal sealed record SupplierCancellation(SupplierWriteOutcome Outcome, FlightCancellationConfirmation? Confirmation);

/// <summary>A cancellation quote (ADR 0037): Done with the quote, NotDone when the supplier gives none, Unknown when it failed.</summary>
internal sealed record SupplierCancellationQuote(SupplierWriteOutcome Outcome, FlightCancellationQuote? Quote);

/// <summary>
/// Ticketing and cancellation calls for the booking orchestration (ADR 0036): exactly one supplier write per call, no
/// retry. As with booking (<see cref="FlightSupplierBooking"/>), any exception once the write has started is unknown.
/// </summary>
internal sealed partial class FlightSupplierFulfilment(FlightProviders providers, ILogger<FlightSupplierFulfilment> logger)
{
    public async Task<SupplierTicketing> IssueAsync(FlightTicketingDetails request, CancellationToken cancellationToken)
    {
        if (providers.FindFor(request.Booking.ProviderId, ProviderOperation.IssueTickets) is not { } provider)
        {
            return new SupplierTicketing(SupplierWriteOutcome.NotDone, []);
        }

        cancellationToken.ThrowIfCancellationRequested();

        Result<FlightTicketingConfirmation, ProviderError> result;
        try
        {
            result = await provider.IssueTicketsAsync(request, cancellationToken);
        }
        catch (Exception exception)
        {
            LogException(logger, "ticketing", provider.Id, request.ClientReference.Value, exception.GetType().Name);
            return new SupplierTicketing(SupplierWriteOutcome.Unknown, []);
        }

        if (result.IsSuccess)
        {
            // Ours only if it names our reference and the booking we asked about, with a real number for each ticket.
            return result.Value.ClientReference == request.ClientReference && result.Value.Booking == request.Booking
                && result.Value.TicketNumbers.Count > 0 && result.Value.TicketNumbers.All(n => !string.IsNullOrWhiteSpace(n))
                ? new SupplierTicketing(SupplierWriteOutcome.Done, result.Value.TicketNumbers)
                : new SupplierTicketing(SupplierWriteOutcome.Unknown, []); // not what was asked: a lookup settles it
        }

        var outcome = ClassifyTicketing(result.Error.Kind);
        if (outcome is SupplierWriteOutcome.Unknown)
        {
            LogUnknown(logger, "ticketing", provider.Id, request.ClientReference.Value, result.Error.Kind);
        }

        return new SupplierTicketing(outcome, []);
    }

    public async Task<SupplierCancellation> CancelAsync(FlightCancellationDetails request, CancellationToken cancellationToken)
    {
        if (providers.FindFor(request.Booking.ProviderId, ProviderOperation.CancelBooking) is not { } provider)
        {
            return new SupplierCancellation(SupplierWriteOutcome.NotDone, null);
        }

        cancellationToken.ThrowIfCancellationRequested();

        Result<FlightCancellationConfirmation, ProviderError> result;
        try
        {
            result = await provider.CancelBookingAsync(request, cancellationToken);
        }
        catch (Exception exception)
        {
            LogException(logger, "cancellation", provider.Id, request.ClientReference.Value, exception.GetType().Name);
            return new SupplierCancellation(SupplierWriteOutcome.Unknown, null);
        }

        if (result.IsSuccess)
        {
            return result.Value.ClientReference == request.ClientReference && result.Value.Booking == request.Booking
                ? new SupplierCancellation(SupplierWriteOutcome.Done, result.Value)
                : new SupplierCancellation(SupplierWriteOutcome.Unknown, null);
        }

        var outcome = ClassifyCancellation(result.Error.Kind);
        if (outcome is SupplierWriteOutcome.Unknown)
        {
            LogUnknown(logger, "cancellation", provider.Id, request.ClientReference.Value, result.Error.Kind);
        }

        return new SupplierCancellation(outcome, null);
    }

    /// <summary>A read (ADR 0037): no capability means no quote; a failure or an exception means it is unavailable for now.</summary>
    public async Task<SupplierCancellationQuote> QuoteAsync(FlightCancellationDetails request, CancellationToken cancellationToken)
    {
        if (providers.FindFor(request.Booking.ProviderId, ProviderOperation.QuoteCancellation) is not { } provider)
        {
            return new SupplierCancellationQuote(SupplierWriteOutcome.NotDone, null);
        }

        try
        {
            var result = await provider.QuoteCancellationAsync(request, cancellationToken);
            return result.IsSuccess
                ? new SupplierCancellationQuote(SupplierWriteOutcome.Done, result.Value)
                : new SupplierCancellationQuote(SupplierWriteOutcome.Unknown, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogException(logger, "cancellation quote", provider.Id, request.ClientReference.Value, exception.GetType().Name);
            return new SupplierCancellationQuote(SupplierWriteOutcome.Unknown, null);
        }
    }

    /// <summary>Only refusals that prove no ticket was issued are definitive; anything else on this write is unknown.</summary>
    internal static SupplierWriteOutcome ClassifyTicketing(ProviderErrorKind kind) =>
        kind is ProviderErrorKind.Rejected or ProviderErrorKind.InvalidRequest or ProviderErrorKind.PriceChanged
            ? SupplierWriteOutcome.NotDone
            : SupplierWriteOutcome.Unknown;

    /// <summary>Only refusals that prove nothing was cancelled are definitive.</summary>
    internal static SupplierWriteOutcome ClassifyCancellation(ProviderErrorKind kind) =>
        kind is ProviderErrorKind.Rejected or ProviderErrorKind.InvalidRequest ? SupplierWriteOutcome.NotDone : SupplierWriteOutcome.Unknown;

    // Our reference and the provider only: never passenger data or supplier messages (security rules).
    [LoggerMessage(Level = LogLevel.Warning, Message = "Flight {Operation} outcome unknown at provider {ProviderId} for client reference {ClientReference} ({ErrorKind}); it will be looked up, never resubmitted.")]
    private static partial void LogUnknown(ILogger logger, string operation, string providerId, string clientReference, ProviderErrorKind errorKind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Flight {Operation} call to provider {ProviderId} for client reference {ClientReference} threw {ExceptionType}; outcome unknown, it will be looked up, never resubmitted.")]
    private static partial void LogException(ILogger logger, string operation, string providerId, string clientReference, string exceptionType);
}
