using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>
/// F-28 (ADR 0040): a flight found booked after it was concluded not booked is cancelled through the supplier: saved as
/// CancellationPending before the call (sent at most once), audited in that save, without a refund case (never charged),
/// settled by the answer or a Worker lookup by our reference.
/// </summary>
public sealed class ResolveBookingReviewHandlerTests
{
    private readonly FakeTimeProvider _clock = new(OrderTests.Now.AddMinutes(1));
    private readonly StubBookings _flights = new();
    private readonly FakeStore _store = new();
    private readonly Order _order = OrderTests.NewOrder();

    public ResolveBookingReviewHandlerTests()
    {
        var context = new TransitionContext(_clock.GetUtcNow(), "system");
        _order.StartBooking(Guid.NewGuid().ToString(), context).IsSuccess.ShouldBeTrue();
        _order.Fail(ItemId, "Not found after the consistency window", context).IsSuccess.ShouldBeTrue();
        _order.SettlePayment(context).ShouldBeOfType<PaymentSettlement.Release>();
        _clock.Advance(TimeSpan.FromHours(1));
        _order.FoundBookedAfterFailure(ItemId, "mock", "LATE01", TicketingStatus.Pending, null, new TransitionContext(_clock.GetUtcNow(), "system")).IsSuccess.ShouldBeTrue();
        _store.Orders.Add(_order);
    }

    private Guid ItemId => _order.Items[0].Id;

    [Fact]
    public async Task F28_cancel_late_booking_saves_pending_before_sending_and_audits()
    {
        OrderItemStatus? statusAtSend = null;
        var savesAtSend = 0;
        var auditsAtSend = 0;
        _flights.DuringCancellation = () => (statusAtSend, savesAtSend, auditsAtSend) = (_order.Items[0].Status, _store.Saves, _store.Audits.Count);

        var result = await Handler().CancelLateBookingAtSupplierAsync(Command(), CancellationToken.None);

        (statusAtSend, savesAtSend, auditsAtSend).ShouldBe((OrderItemStatus.CancellationPending, 1, 1)); // saved, with its audit entry, before the call
        (result.Value.Status, result.Value.Resolved).ShouldBe((OrderItemStatus.Cancelled, true));
        _flights.Cancelled.ShouldBe([ItemId.ToString()]);
        var audit = _store.Audits.ShouldHaveSingleItem();
        (audit.Action, audit.Target, audit.Actor).ShouldBe((ResolveBookingReviewHandler.SupplierCancelAction, $"order-item:{ItemId}", "staff:s1"));
        audit.After.ShouldBe("CancellationPending; TICKET-28");
        _order.Timeline.Last().Reason.ShouldBe("Cancelled at the supplier; never charged; no refund due");
        _store.Published.ShouldBeEmpty(); // no customer notice, no second settlement
        _order.Status.ShouldBe(OrderStatus.Failed);
    }

    [Fact]
    public async Task F28_repeat_after_send_is_not_booked_after_release()
    {
        await Handler().CancelLateBookingAtSupplierAsync(Command(), CancellationToken.None);

        var repeat = await Handler().CancelLateBookingAtSupplierAsync(Command(), CancellationToken.None);

        (repeat.Value.AlreadySettled, repeat.Value.Status).ShouldBe((true, OrderItemStatus.Cancelled));
        _flights.Cancelled.Count.ShouldBe(1);
    }

    [Fact]
    public async Task F28_a_lost_save_sends_nothing()
    {
        _store.FailNextSaves = 1;

        var result = await Handler().CancelLateBookingAtSupplierAsync(Command(), CancellationToken.None);

        result.Error.ShouldBe(BookingReviewFailure.Conflict);
        _flights.Cancelled.ShouldBeEmpty();
    }

    [Fact]
    public async Task F28_a_plain_review_item_is_not_cancelled_this_way()
    {
        var order = OrderTests.OrderAt(OrderItemStatus.Booking, out var item);
        order.RequireManualReview(item, "Mismatch", new TransitionContext(_clock.GetUtcNow(), "system"), "mock:MIS001").IsSuccess.ShouldBeTrue();
        _store.Orders.Add(order);

        var result = await Handler().CancelLateBookingAtSupplierAsync(Command() with { OrderId = order.Id, ItemId = item }, CancellationToken.None);

        (result.Value.AlreadySettled, result.Value.Status).ShouldBe((true, OrderItemStatus.ManualReview));
        _flights.Cancelled.ShouldBeEmpty();
        (await Handler().CancelLateBookingAtSupplierAsync(Command() with { Reason = "<b>" }, CancellationToken.None)).Error.ShouldBe(BookingReviewFailure.InvalidRequest);
    }

    [Fact]
    public async Task F28_accept_after_release_is_hold_released_and_desk_cancel_needs_the_supplier_first()
    {
        var accept = await Handler().RecordOutcomeAsync(
            new RecordBookingReviewOutcome(_order.Id, ItemId, BookingReviewOutcome.AcceptAsBooked, null, true, true, "s1", "TICKET-28", Source()), CancellationToken.None);
        var desk = await Handler().RecordOutcomeAsync(
            new RecordBookingReviewOutcome(_order.Id, ItemId, BookingReviewOutcome.CancelledAtSupplier, "DESK-1", false, false, "s1", "TICKET-28", Source()), CancellationToken.None);

        (accept.Error, desk.Error).ShouldBe((BookingReviewFailure.HoldReleased, BookingReviewFailure.SupplierCancelFirst));
        _order.Items[0].Status.ShouldBe(OrderItemStatus.ManualReview);
    }

    [Fact]
    public async Task F28_late_booking_cancelled_without_refund_case_notes_no_refund_and_no_alert()
    {
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Cancelled, "BookingCancelled", null, null);
        var context = new TransitionContext(_clock.GetUtcNow(), "staff:s1");
        _order.RequestSupplierCancellation(ItemId, _clock.GetUtcNow().AddMinutes(5), "cancel", context).IsSuccess.ShouldBeTrue();

        await Cancellations().SendAsync(_order, ItemId, caseId: null, context);

        _order.Items[0].Status.ShouldBe(OrderItemStatus.Cancelled);
        _order.Timeline.Last().Reason.ShouldBe("Cancelled at the supplier; never charged; no refund due");
        _store.Published.OfType<OrderCancellationRecorded>().ShouldBeEmpty();
    }

    [Fact]
    public async Task F28_refused_unticketed_late_booking_lapses_and_never_says_cancelled_at_the_supplier()
    {
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.NotCancelled, null, null, "Refused by the airline");
        var context = new TransitionContext(_clock.GetUtcNow(), "staff:s1");
        _order.RequestSupplierCancellation(ItemId, _clock.GetUtcNow().AddMinutes(5), "cancel", context).IsSuccess.ShouldBeTrue();

        await Cancellations().SendAsync(_order, ItemId, caseId: null, context);

        _order.Items[0].Status.ShouldBe(OrderItemStatus.Cancelled); // lapses at its ticketing deadline
        _order.Timeline.Last().Reason.ShouldBe("Supplier refused; never ticketed, the booking lapses at its ticketing deadline; never charged; no refund due");
        _order.Timeline.ShouldNotContain(e => e.Reason == "Cancelled at the supplier; never charged; no refund due");
        _store.Published.OfType<OrderCancellationRecorded>().ShouldBeEmpty();
    }

    [Fact]
    public async Task F28_worker_lookup_settles_late_booking_cancellation()
    {
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Unknown);
        await Handler().CancelLateBookingAtSupplierAsync(Command(), CancellationToken.None);
        _order.Items[0].Status.ShouldBe(OrderItemStatus.CancellationPending);

        _clock.Advance(TimeSpan.FromMinutes(10));
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Cancelled, "mock", "LATE01", CancellationKind: "BookingCancelled");
        await Cancellations().ResolveAsync(_order.Id, ItemId, new TransitionContext(_clock.GetUtcNow(), FlightTicketing.Actor, "trace-w"), CancellationToken.None);

        _order.Items[0].Status.ShouldBe(OrderItemStatus.Cancelled);
        _order.Timeline.Last().Reason.ShouldBe("Cancelled at the supplier; never charged; no refund due");
        _flights.Cancelled.Count.ShouldBe(1); // looked up, never sent again
        _store.Published.ShouldBeEmpty();
    }

    private CancelLateBookingAtSupplier Command() => new(_order.Id, ItemId, "s1", "TICKET-28", Source());

    private static AuditSource Source() => new("trace-r", null, null);

    private ResolveBookingReviewHandler Handler() =>
        new(_store, new BookingOrchestrator(_store, _flights, new StubHotelBookings(), new NoTravellers(), _clock, Options.Create(new BookingReconciliationOptions()),
                NullLogger<BookingOrchestrator>.Instance),
            Cancellations(), Options.Create(new TicketingOptions()), _clock);

    private FlightCancellations Cancellations() =>
        new(_store, new FakeRefundCaseStore(), new FakeCancellationRequestStore(), _flights, Options.Create(new TicketingOptions()), Options.Create(new RefundOptions()),
            NullLogger<FlightCancellations>.Instance);

    private sealed class NoTravellers : Customers.Contracts.IOrderTravellers
    {
        public Task<Customers.Contracts.OrderTravellersReadiness> GetReadinessAsync(Guid orderId, string customerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Customers.Contracts.BookingTravellers?> GetForBookingAsync(Guid orderId, string customerId, string? correlationId, CancellationToken cancellationToken) =>
            throw new NotSupportedException("A review never books.");
    }
}
