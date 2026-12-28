using Microsoft.Extensions.Options;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Application;

/// <summary>
/// A staff member asks for a booking in manual review to be checked with the supplier. <paramref name="Reason"/> is a
/// ticket reference or a short note (never personal data); <paramref name="StaffId"/> comes from the validated staff token.
/// </summary>
internal sealed record CheckBookingReview(Guid OrderId, Guid ItemId, string StaffId, string Reason, AuditSource Source)
{
    public const int MaxReasonLength = AuditReasons.MaxLength;

    public bool IsValid() => AuditReasons.IsValid(Reason) && StaffId is { Length: > 0 and <= 64 };
}

internal enum BookingReviewFailure
{
    InvalidRequest,
    NotFound,

    /// <summary>The order changed at the same time: nothing was saved; check again.</summary>
    Conflict,

    /// <summary>No supplier booking was ever seen under our reference for this item: there is nothing to accept.</summary>
    NoSupplierBookingSeen,

    /// <summary>ADR 0040: the booking was found after the payment hold was released: it cannot be accepted (nothing can be charged).</summary>
    HoldReleased,

    /// <summary>ADR 0040: a flight found booked after release is cancelled through the supplier first; a desk record only after it refused.</summary>
    SupplierCancelFirst,

    /// <summary>ADR 0040: the item is not a flight found booked after release and in review: there is nothing to cancel this way.</summary>
    NotBookedAfterRelease,
}

/// <param name="Resolved">The check settled the item (Confirmed or Failed); false when it stays in review.</param>
/// <param name="AlreadySettled">The item was no longer in review (a repeat, or settled meanwhile): nothing was done; <paramref name="Status"/> is where it stands.</param>
internal sealed record BookingReviewResult(Guid OrderId, Guid ItemId, OrderItemStatus Status, bool Resolved, bool AlreadySettled = false);

/// <summary>
/// The way out of a booking's manual review (booking-lifecycle.md): never what someone says the supplier holds, only what
/// a lookup by our reference shows (<see cref="BookingOrchestrator.CheckReviewAsync"/>). The item's new state,
/// the payment's settlement (outbox), the timeline entry and the audit entry are saved together. Never books.
/// </summary>
internal sealed class ResolveBookingReviewHandler(
    IOrderStore store, BookingOrchestrator booking, FlightCancellations cancellations, IOptions<TicketingOptions> ticketing, TimeProvider timeProvider)
{
    public const string Action = "bookings.review.check";

    public async Task<Result<BookingReviewResult, BookingReviewFailure>> HandleAsync(CheckBookingReview command, CancellationToken cancellationToken)
    {
        if (!command.IsValid())
        {
            return Failure(BookingReviewFailure.InvalidRequest);
        }

        if (await store.FindAsync(command.OrderId, cancellationToken) is not { } order
            || order.Items.SingleOrDefault(i => i.Id == command.ItemId) is not { } item)
        {
            return Failure(BookingReviewFailure.NotFound);
        }

        // State-based idempotency (ADR 0022): a repeat after the item left review changes nothing and says where it stands.
        if (item.Status is not OrderItemStatus.ManualReview)
        {
            return Result<BookingReviewResult, BookingReviewFailure>.Success(
                new BookingReviewResult(order.Id, item.Id, item.Status, item.Status is OrderItemStatus.Confirmed or OrderItemStatus.Failed, AlreadySettled: true));
        }

        var context = new TransitionContext(timeProvider.GetUtcNow(), $"staff:{command.StaffId}", command.Source.CorrelationId);
        var after = await booking.CheckReviewAsync(order, item.Id, command.Reason, context, cancellationToken);
        store.Audit(AuditEntry.For(command.Source, context.At, context.Actor, Action, $"order-item:{item.Id}",
            $"{OrderItemStatus.ManualReview}", $"{after}; {command.Reason}"));

        if (await store.TrySaveAsync(cancellationToken))
        {
            return Result<BookingReviewResult, BookingReviewFailure>.Success(new BookingReviewResult(order.Id, item.Id, after, after is not OrderItemStatus.ManualReview));
        }

        // Nothing was saved (the order changed at the same time): the attempt itself is still audited, on its own.
        store.Audit(AuditEntry.For(command.Source, context.At, context.Actor, Action, $"order-item:{item.Id}",
            $"{OrderItemStatus.ManualReview}", $"not saved: the order changed at the same time; {command.Reason}"));
        await store.TrySaveAsync(cancellationToken);
        return Failure(BookingReviewFailure.Conflict);
    }

    public const string OutcomeAction = "bookings.review.outcome";

    /// <summary>
    /// A staff outcome for a booking in review (ADR 0025): cancelled at the supplier's desk (with its reference as
    /// evidence), or accepted as booked (only a booking seen under our reference, with the person's confirmation that its
    /// travellers and flights are the customer's at no more than the agreed price). The item's state, the payment's
    /// settlement (outbox), the customer's notice, the timeline and the audit entry are saved together. Never books.
    /// </summary>
    public async Task<Result<BookingReviewResult, BookingReviewFailure>> RecordOutcomeAsync(RecordBookingReviewOutcome command, CancellationToken cancellationToken)
    {
        if (!command.IsValid())
        {
            return Failure(BookingReviewFailure.InvalidRequest);
        }

        if (await store.FindAsync(command.OrderId, cancellationToken) is not { } order
            || order.Items.SingleOrDefault(i => i.Id == command.ItemId) is not { } item)
        {
            return Failure(BookingReviewFailure.NotFound);
        }

        if (item.Status is not OrderItemStatus.ManualReview)
        {
            return Result<BookingReviewResult, BookingReviewFailure>.Success(
                new BookingReviewResult(order.Id, item.Id, item.Status, item.Status is OrderItemStatus.Confirmed or OrderItemStatus.Failed, AlreadySettled: true));
        }

        var context = new TransitionContext(timeProvider.GetUtcNow(), $"staff:{command.StaffId}", command.Source.CorrelationId);
        var applied = command.Outcome is BookingReviewOutcome.CancelledAtSupplier
            ? order.CancelledAtSupplier(item.Id, command.SupplierReference!, context)
            : order.AcceptAsBooked(item.Id, context);
        if (!applied.IsSuccess)
        {
            return Failure(applied.Error switch
            {
                OrderTransitionError.HoldReleased => BookingReviewFailure.HoldReleased,
                OrderTransitionError.Illegal when item.BookedAfterReleaseAt is not null => BookingReviewFailure.SupplierCancelFirst,
                // No booking was ever seen under our reference: nothing to accept or cancel (a supplier lookup decides instead).
                _ => BookingReviewFailure.NoSupplierBookingSeen,
            });
        }

        var seen = order.MismatchedBooking(item.Id) is { } supplierBooking ? $"{supplierBooking.ProviderId}:{supplierBooking.Locator}" : "none";

        booking.SettleAfterReviewOutcome(order, context);
        store.Audit(AuditEntry.For(command.Source, context.At, context.Actor, OutcomeAction, $"order-item:{item.Id}",
            $"{OrderItemStatus.ManualReview}",
            $"{item.Status} ({command.Outcome}; seen booking {seen}{(command.SupplierReference is { } desk ? $"; supplier reference {desk}" : "; same travellers and flights, price not above agreed: confirmed")}); {command.Reason}"));
        if (await store.TrySaveAsync(cancellationToken))
        {
            return Result<BookingReviewResult, BookingReviewFailure>.Success(new BookingReviewResult(order.Id, item.Id, item.Status, Resolved: true));
        }

        store.Audit(AuditEntry.For(command.Source, context.At, context.Actor, OutcomeAction, $"order-item:{item.Id}",
            $"{OrderItemStatus.ManualReview}", $"not saved: the order changed at the same time; {command.Reason}"));
        await store.TrySaveAsync(cancellationToken);
        return Failure(BookingReviewFailure.Conflict);
    }

    public const string SupplierCancelAction = "bookings.review.supplier-cancel";

    /// <summary>
    /// ADR 0040: staff cancel at the supplier a flight found booked after it was concluded not booked (the default until
    /// Q24 is answered: never kept without a charge). Saved as CancellationPending BEFORE the call, with its audit entry,
    /// so only the request that saved it sends; then the answer is applied (cancelled, refused: back to review, or unknown:
    /// looked up by the Worker by our reference). No refund case: nothing was charged. State-based idempotency: a repeat
    /// finds the item no longer in review and changes nothing.
    /// </summary>
    public async Task<Result<BookingReviewResult, BookingReviewFailure>> CancelLateBookingAtSupplierAsync(CancelLateBookingAtSupplier command, CancellationToken cancellationToken)
    {
        if (!command.IsValid())
        {
            return Failure(BookingReviewFailure.InvalidRequest);
        }

        if (await store.FindAsync(command.OrderId, cancellationToken) is not { } order
            || order.Items.SingleOrDefault(i => i.Id == command.ItemId) is not { } item)
        {
            return Failure(BookingReviewFailure.NotFound);
        }

        if (item is not { Status: OrderItemStatus.ManualReview, Product: OrderProduct.Flight, BookedAfterReleaseAt: not null })
        {
            return Result<BookingReviewResult, BookingReviewFailure>.Success(new BookingReviewResult(order.Id, item.Id, item.Status, Resolved: false, AlreadySettled: true));
        }

        var context = new TransitionContext(timeProvider.GetUtcNow(), $"staff:{command.StaffId}", command.Source.CorrelationId);
        var requested = order.RequestSupplierCancellation(item.Id, context.At + ticketing.Value.LookupAfter,
            $"Cancellation sent to the supplier by operations: booked after the payment hold was released ({command.Reason})", context);
        if (!requested.IsSuccess)
        {
            return Result<BookingReviewResult, BookingReviewFailure>.Success(new BookingReviewResult(order.Id, item.Id, item.Status, Resolved: false, AlreadySettled: true));
        }

        var seen = item is { ProviderId: { } provider, SupplierLocator: { } locator } ? $"{provider}:{locator}" : "none";
        store.Audit(AuditEntry.For(command.Source, context.At, context.Actor, SupplierCancelAction, $"order-item:{item.Id}",
            $"{OrderItemStatus.ManualReview} (booked after release; booking {seen})", $"{OrderItemStatus.CancellationPending}; {command.Reason}"));
        if (!await store.TrySaveAsync(cancellationToken))
        {
            store.Audit(AuditEntry.For(command.Source, context.At, context.Actor, SupplierCancelAction, $"order-item:{item.Id}",
                $"{OrderItemStatus.ManualReview}", $"not saved: the order changed at the same time; {command.Reason}"));
            await store.TrySaveAsync(cancellationToken);
            return Failure(BookingReviewFailure.Conflict);
        }

        // Only the request that saved it sends (the item is CancellationPending now, under its row version).
        await cancellations.SendAsync(order, item.Id, caseId: null, context);
        var now = await store.FindAsync(order.Id, CancellationToken.None);
        var status = now?.Items.Single(i => i.Id == item.Id).Status ?? OrderItemStatus.CancellationPending;
        return Result<BookingReviewResult, BookingReviewFailure>.Success(new BookingReviewResult(order.Id, item.Id, status, Resolved: status is not OrderItemStatus.CancellationPending));
    }

    private static Result<BookingReviewResult, BookingReviewFailure> Failure(BookingReviewFailure failure) =>
        Result<BookingReviewResult, BookingReviewFailure>.Failure(failure);
}

/// <summary>
/// A staff outcome for a booking in review (ADR 0025). <paramref name="SupplierReference"/> is the supplier desk's
/// cancellation reference (required to record a cancellation). Accepting needs the person's two confirmations.
/// </summary>
internal sealed record RecordBookingReviewOutcome(
    Guid OrderId, Guid ItemId, BookingReviewOutcome Outcome, string? SupplierReference, bool SameTravellersAndFlights, bool PriceNotAboveAgreed,
    string StaffId, string Reason, AuditSource Source)
{
    public bool IsValid() =>
        AuditReasons.IsValid(Reason) && StaffId is { Length: > 0 and <= 64 }
        && Outcome switch
        {
            BookingReviewOutcome.CancelledAtSupplier => AuditReasons.IsValid(SupplierReference),
            BookingReviewOutcome.AcceptAsBooked => SameTravellersAndFlights && PriceNotAboveAgreed,
            _ => false,
        };
}

/// <summary>ADR 0040: staff cancel at the supplier a flight found booked after release; <paramref name="Reason"/> is a ticket reference.</summary>
internal sealed record CancelLateBookingAtSupplier(Guid OrderId, Guid ItemId, string StaffId, string Reason, AuditSource Source)
{
    public bool IsValid() => AuditReasons.IsValid(Reason) && StaffId is { Length: > 0 and <= 64 };
}
