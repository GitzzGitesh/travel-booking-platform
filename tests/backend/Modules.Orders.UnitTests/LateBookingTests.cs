using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>
/// F-28 (ADR 0040): a supplier booking found after its item was concluded not booked. It leaves Failed only to review,
/// is never charged or ticketed until a person decides, and is accepted only while the payment hold is still held.
/// </summary>
public sealed class LateBookingTests
{
    private static readonly TransitionContext _system = new(OrderTests.Now.AddMinutes(1), "system", "trace-1");
    private static readonly TransitionContext _later = new(OrderTests.Now.AddHours(2), "system:booking-reconciliation", "trace-2");
    private static readonly TransitionContext _staff = new(OrderTests.Now.AddHours(3), "staff:s1", "trace-3");

    [Fact]
    public void F28_found_booked_after_failure_moves_to_review_with_supplier_booking()
    {
        var order = Failed(released: true, out var item);

        order.FoundBookedAfterFailure(item, "mock", "LATE01", TicketingStatus.Pending, null, _later).Value.ShouldBe(OrderItemStatus.ManualReview);

        var late = order.Items[0];
        (late.Status, late.ProviderId, late.SupplierLocator, late.BookedAfterReleaseAt).ShouldBe((OrderItemStatus.ManualReview, "mock", "LATE01", _later.At));
        var entry = order.Timeline.Last();
        (entry.FromStatus, entry.ToStatus, entry.ProviderReference).ShouldBe(("Failed", "ManualReview", "mock:LATE01"));
        entry.Reason.ShouldContain("the payment hold was released");
        entry.Reason.ShouldContain("never charged until a person decides");
        order.MismatchedBooking(item).ShouldBe(("mock", "LATE01"));
        order.HadSupplierMismatch(item).ShouldBeTrue();
    }

    [Fact]
    public void F28_found_with_the_hold_still_held_says_so()
    {
        var order = Failed(released: false, out var item);

        order.FoundBookedAfterFailure(item, "mock", "LATE01", TicketingStatus.Pending, null, _later).IsSuccess.ShouldBeTrue();

        order.Timeline.Last().Reason.ShouldContain("the payment hold is still held");
        order.Status.ShouldBe(OrderStatus.Pending); // in review until a person decides
    }

    public static TheoryData<string> EveryStatusButFailed() =>
        [.. Enum.GetValues<OrderItemStatus>().Where(s => s is not (OrderItemStatus.Draft or OrderItemStatus.Failed)).Select(s => s.ToString())];

    [Theory]
    [MemberData(nameof(EveryStatusButFailed))]
    public void F28_found_booked_after_failure_is_illegal_from_every_state_but_Failed(string statusName)
    {
        var status = Enum.Parse<OrderItemStatus>(statusName);
        var order = OrderTests.OrderAt(status, out var item);
        var entries = order.Timeline.Count;

        order.FoundBookedAfterFailure(item, "mock", "LATE01", TicketingStatus.Pending, null, _later).Error
            .ShouldBe(new OrderTransitionError.Illegal(status, OrderItemStatus.ManualReview));

        (order.Items[0].Status, order.Items[0].BookedAfterReleaseAt, order.Timeline.Count).ShouldBe((status, null, entries));
    }

    [Fact]
    public void F28_repeat_same_booking_is_noop_other_booking_conflicts()
    {
        var order = Late(released: true, out var item);
        var entries = order.Timeline.Count;

        order.FoundBookedAfterFailure(item, "mock", "LATE01", TicketingStatus.Pending, null, _staff).Value.ShouldBe(OrderItemStatus.ManualReview);
        order.FoundBookedAfterFailure(item, "mock", "OTHER9", TicketingStatus.Pending, null, _staff).Error
            .ShouldBe(new OrderTransitionError.ConflictingReference("supplierLocator"));
        order.FoundBookedAfterFailure(item, " ", "LATE01", TicketingStatus.Pending, null, _staff).Error
            .ShouldBe(new OrderTransitionError.MissingReference("supplierLocator"));

        (order.Timeline.Count, order.Items[0].SupplierLocator).ShouldBe((entries, "LATE01"));
    }

    [Fact]
    public void F28_late_booking_with_tickets_records_them_and_never_lapses()
    {
        var order = Late(released: true, out var item, tickets: ["9990000000001"]);

        (order.Items[0].TicketNumbers, order.Items[0].NeverTicketed, order.Items[0].Ticketing).ShouldBe(("9990000000001", false, TicketingStatus.Issued));

        // A refusal of its cancellation never lets it "lapse": it goes back to review.
        Cancel(order, item);
        order.RefuseSupplierCancellation(item, "The supplier refused", _staff.At.AddMinutes(10), _staff).Value.ShouldBe(OrderItemStatus.ManualReview);
    }

    [Fact]
    public void F28_late_booking_reported_issued_without_numbers_never_lapses()
    {
        var order = Failed(released: true, out var item);
        order.FoundBookedAfterFailure(item, "mock", "LATE01", TicketingStatus.Issued, null, _later).IsSuccess.ShouldBeTrue();

        (order.Items[0].TicketNumbers, order.Items[0].NeverTicketed, order.Items[0].Ticketing).ShouldBe((null, false, TicketingStatus.Issued));

        // The airline may hold a ticket: a refused cancellation goes back to review, never lapses to Cancelled.
        Cancel(order, item);
        order.RefuseSupplierCancellation(item, "The supplier refused", _staff.At.AddMinutes(10), _staff).Value.ShouldBe(OrderItemStatus.ManualReview);
        order.Items[0].Status.ShouldBe(OrderItemStatus.ManualReview);
    }

    [Fact]
    public void F28_uncharged_late_booking_keeps_order_Failed()
    {
        var order = Late(released: true, out var item);
        order.Status.ShouldBe(OrderStatus.Failed);

        Cancel(order, item);
        order.Status.ShouldBe(OrderStatus.Failed);

        order.ConfirmSupplierCancellation(item, "BookingCancelled", null, _staff).Value.ShouldBe(OrderItemStatus.Cancelled);
        order.Status.ShouldBe(OrderStatus.Failed); // the customer still reads "not booked, not charged"
        order.IsUnchargedLateBooking(order.Items[0]).ShouldBeTrue();
    }

    [Fact]
    public void F28_accept_refused_once_hold_released()
    {
        var order = Late(released: true, out var item);

        order.AcceptAsBooked(item, _staff).Error.ShouldBe(new OrderTransitionError.HoldReleased(item));
        order.Confirm(item, "mock", "LATE01", _staff).Error.ShouldBe(new OrderTransitionError.HoldReleased(item)); // nor by a lookup

        order.Items[0].Status.ShouldBe(OrderItemStatus.ManualReview);
        order.SettlePayment(_staff).ShouldBeNull(); // never a second settlement: nothing is captured
    }

    [Fact]
    public void F28_accept_allowed_while_hold_held_charges_agreed_price()
    {
        var order = Late(released: false, out var item, tickets: ["9990000000001"]);
        order.SettlePayment(_staff).ShouldBeNull(); // review blocks settlement

        order.AcceptAsBooked(item, _staff).Value.ShouldBe(OrderItemStatus.Fulfilled); // its tickets are kept

        order.Items[0].BookedAfterReleaseAt.ShouldBeNull(); // an ordinary booking from now on
        var capture = order.SettlePayment(_staff).ShouldBeOfType<PaymentSettlement.Capture>();
        capture.Amount.ShouldBe(OrderTests.Price);
        order.Status.ShouldBe(OrderStatus.Confirmed);
    }

    [Fact]
    public void F28_supplier_cancel_from_review_only_for_late_flight()
    {
        // A plain mismatch in review: no late booking, so no supplier cancellation from review.
        var mismatch = OrderTests.OrderAt(OrderItemStatus.Booking, out var mismatchItem);
        mismatch.RequireManualReview(mismatchItem, "Mismatch", _system, "mock:MIS001").IsSuccess.ShouldBeTrue();
        mismatch.RequestSupplierCancellation(mismatchItem, _staff.At.AddMinutes(5), "cancel", _staff).Error
            .ShouldBe(new OrderTransitionError.Illegal(OrderItemStatus.ManualReview, OrderItemStatus.CancellationPending));

        // A late hotel booking: hotels have no supplier cancel (a desk record instead).
        var hotel = LateHotel(out var hotelItem);
        hotel.RequestSupplierCancellation(hotelItem, _staff.At.AddMinutes(5), "cancel", _staff).Error
            .ShouldBe(new OrderTransitionError.Illegal(OrderItemStatus.ManualReview, OrderItemStatus.CancellationPending));

        var order = Late(released: true, out var item);
        order.RequestSupplierCancellation(item, _staff.At.AddMinutes(5), "cancel", _staff).Value.ShouldBe(OrderItemStatus.CancellationPending);
        (order.Timeline.Last().FromStatus, order.Timeline.Last().ProviderReference).ShouldBe(("ManualReview", "mock:LATE01"));
    }

    [Fact]
    public void F28_refused_cancel_of_ticketed_late_booking_returns_to_review()
    {
        var order = Late(released: true, out var item, tickets: ["9990000000001"]);
        Cancel(order, item);

        order.RefuseSupplierCancellation(item, "The supplier refused", _staff.At.AddMinutes(10), _staff).Value.ShouldBe(OrderItemStatus.ManualReview);

        order.Items[0].SupplierRefusedCancellation.ShouldBeTrue();
        order.Status.ShouldBe(OrderStatus.Failed);
    }

    [Fact]
    public void F28_refused_cancel_of_unticketed_late_booking_lapses_to_Cancelled()
    {
        var order = Late(released: true, out var item);
        Cancel(order, item);

        order.RefuseSupplierCancellation(item, "The supplier refused", _staff.At.AddMinutes(10), _staff).Value.ShouldBe(OrderItemStatus.Cancelled);
    }

    [Fact]
    public void F28_desk_cancel_of_late_flight_needs_supplier_refusal()
    {
        var order = Late(released: true, out var item, tickets: ["9990000000001"]);

        order.CancelledAtSupplier(item, "DESK-1", _staff).Error.ShouldBe(new OrderTransitionError.Illegal(OrderItemStatus.ManualReview, OrderItemStatus.Failed));

        Cancel(order, item);
        order.RefuseSupplierCancellation(item, "The supplier refused", _staff.At.AddMinutes(10), _staff).IsSuccess.ShouldBeTrue();
        order.CancelledAtSupplier(item, "DESK-1", _staff).Value.ShouldBe(OrderItemStatus.Failed);

        // A hotel is recorded from the desk directly.
        var hotel = LateHotel(out var hotelItem);
        hotel.CancelledAtSupplier(hotelItem, "DESK-2", _staff).Value.ShouldBe(OrderItemStatus.Failed);
    }

    [Fact]
    public void F28_no_second_settlement_after_late_booking_cancelled()
    {
        var order = Late(released: true, out var item);
        Cancel(order, item);
        order.ConfirmSupplierCancellation(item, "BookingCancelled", null, _staff).IsSuccess.ShouldBeTrue();

        order.SettlePayment(_staff).ShouldBeNull();
    }

    [Fact]
    public void F28_late_booking_cancelled_with_the_hold_held_releases_it_as_not_booked()
    {
        var order = Late(released: false, out var item);
        Cancel(order, item);
        order.ConfirmSupplierCancellation(item, "BookingCancelled", null, _staff).IsSuccess.ShouldBeTrue();

        order.SettlePayment(_staff).ShouldBeOfType<PaymentSettlement.Release>();
        order.Timeline.Last().Reason.ShouldBe("Nothing was booked: the payment hold is to be released");
        order.Status.ShouldBe(OrderStatus.Failed);
    }

    // Booking → Failed (concluded not booked), with the hold released or not yet.
    private static Order Failed(bool released, out Guid item)
    {
        var order = OrderTests.NewOrder();
        item = order.Items[0].Id;
        order.StartBooking(Guid.NewGuid().ToString(), _system).IsSuccess.ShouldBeTrue();
        order.Fail(item, "Not found after the consistency window", _system).IsSuccess.ShouldBeTrue();
        if (released)
        {
            order.SettlePayment(_system).ShouldBeOfType<PaymentSettlement.Release>();
        }

        return order;
    }

    private static Order Late(bool released, out Guid item, IReadOnlyList<string>? tickets = null)
    {
        var order = Failed(released, out item);
        order.FoundBookedAfterFailure(item, "mock", "LATE01", tickets is null ? TicketingStatus.Pending : TicketingStatus.Issued, tickets, _later).IsSuccess.ShouldBeTrue();
        return order;
    }

    private static Order LateHotel(out Guid item)
    {
        var order = Order.CreateForHotel("cust-1", "key-h", Guid.NewGuid(), ItemPrice.WithoutCharges(OrderTests.Price), OrderTests.Now.AddMinutes(30), null,
            new TransitionContext(OrderTests.Now, "customer", "trace-h"), new TravellerNeeds(1, 0, 0, false, new DateOnly(2027, 4, 13)), CancellationTerms.NonRefundable);
        item = order.Items[0].Id;
        order.StartBooking(Guid.NewGuid().ToString(), _system).IsSuccess.ShouldBeTrue();
        order.Fail(item, "Refused", _system).IsSuccess.ShouldBeTrue();
        order.SettlePayment(_system).ShouldBeOfType<PaymentSettlement.Release>();
        order.FoundBookedAfterFailure(item, "mock-hotels", "HCONF1", null, null, _later).IsSuccess.ShouldBeTrue();
        return order;
    }

    private static void Cancel(Order order, Guid item) =>
        order.RequestSupplierCancellation(item, _staff.At.AddMinutes(5), "cancel", _staff).Value.ShouldBe(OrderItemStatus.CancellationPending);
}
