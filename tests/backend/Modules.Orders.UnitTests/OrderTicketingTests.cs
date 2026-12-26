using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>
/// Flight ticketing on the order (ADR 0036): a booked flight is charged only once its tickets are issued, a flight whose
/// tickets failed is never charged, and hotels are still charged on confirmation.
/// </summary>
public sealed class OrderTicketingTests
{
    private static readonly Guid _paymentId = Guid.NewGuid();
    private static readonly TransitionContext _system = new(OrderTests.Now.AddMinutes(1), "system", "trace-1");
    private static readonly DateTimeOffset _deadline = OrderTests.Now.AddHours(24);

    [Fact]
    public void A_booked_flight_awaiting_tickets_is_pending_and_never_charged()
    {
        var order = BookedFlight(out var item);

        order.Items[0].AwaitsTickets.ShouldBeTrue();
        order.Items[0].IsChargeable.ShouldBeFalse();
        order.Items[0].TicketingDeadline.ShouldBe(_deadline);
        order.Status.ShouldBe(OrderStatus.Pending);
        order.SettlePayment(_system).ShouldBeNull();

        order.StartTicketing(item, _system).Value.ShouldBe(OrderItemStatus.Ticketing);
        order.Items[0].TicketingStartedAt.ShouldBe(_system.At);
        order.Status.ShouldBe(OrderStatus.Pending);
        order.SettlePayment(_system).ShouldBeNull();
        order.PaymentSettlementRequestedAt.ShouldBeNull();
    }

    [Fact]
    public void Issued_tickets_fulfil_the_flight_and_charge_its_agreed_price_once()
    {
        var order = BookedFlight(out var item);
        order.StartTicketing(item, _system);

        order.Fulfil(item, [" 9990000000001 ", "9990000000002"], _system).Value.ShouldBe(OrderItemStatus.Fulfilled);

        order.Items[0].TicketNumbers.ShouldBe("9990000000001,9990000000002");
        order.Items[0].Ticketing.ShouldBe(TicketingStatus.Issued);
        order.Status.ShouldBe(OrderStatus.Confirmed);
        order.Timeline.Last().ProviderReference.ShouldBe("mock:ABC234");
        order.SettlePayment(_system).ShouldBe(new PaymentSettlement.Capture(_paymentId, OrderTests.Price));
        order.SettlePayment(_system).ShouldBeNull(); // once per order
    }

    [Fact]
    public void A_flight_booked_already_ticketed_is_fulfilled_straight_from_confirmed()
    {
        var order = BookedFlight(out var item);

        order.Fulfil(item, ["9990000000001"], _system).Value.ShouldBe(OrderItemStatus.Fulfilled);

        order.SettlePayment(_system).ShouldBeOfType<PaymentSettlement.Capture>();
    }

    [Fact]
    public void Fulfilment_needs_ticket_numbers_and_never_overwrites_them()
    {
        var order = BookedFlight(out var item);
        var entries = order.Timeline.Count;

        order.Fulfil(item, [], _system).Error.ShouldBe(new OrderTransitionError.MissingReference("ticketNumbers"));
        order.Fulfil(item, ["  "], _system).Error.ShouldBe(new OrderTransitionError.MissingReference("ticketNumbers"));
        order.Fulfil(item, ["999,000"], _system).Error.ShouldBe(new OrderTransitionError.MissingReference("ticketNumbers"));
        order.Timeline.Count.ShouldBe(entries);

        order.Fulfil(item, ["9990000000001"], _system).IsSuccess.ShouldBeTrue();
        var fulfilled = order.Timeline.Count;
        order.Fulfil(item, ["9990000000001"], _system).Value.ShouldBe(OrderItemStatus.Fulfilled); // a replay changes nothing
        order.Timeline.Count.ShouldBe(fulfilled);
        order.Fulfil(item, ["9990000000009"], _system).Error.ShouldBe(new OrderTransitionError.ConflictingReference("ticketNumbers"));
        order.Items[0].TicketNumbers.ShouldBe("9990000000001");
    }

    [Fact]
    public void Tickets_definitely_not_issued_fail_the_flight_and_release_the_hold_once_its_booking_is_cancelled()
    {
        var order = BookedFlight(out var item);
        order.StartTicketing(item, _system);

        order.FailFulfilment(item, "The supplier refused to issue the tickets", _system).Value.ShouldBe(OrderItemStatus.FulfilmentFailed);

        order.Items[0].IsChargeable.ShouldBeFalse();
        order.Items[0].FulfilmentFailedAt.ShouldBe(_system.At);
        order.Items[0].AwaitsSupplierCancel.ShouldBeTrue();
        order.Status.ShouldBe(OrderStatus.Pending); // the booking is still at the supplier: the hold waits
        order.SettlePayment(_system).ShouldBeNull();

        order.SettleSupplierCancel(item, SupplierCancelOutcome.Cancelled, "Cancelled at the supplier", _system).ShouldBeTrue();

        order.Status.ShouldBe(OrderStatus.Failed);
        order.SettlePayment(_system).ShouldBe(new PaymentSettlement.Release(_paymentId));
    }

    [Fact]
    public void A_ticketed_status_without_ticket_numbers_is_not_proof_and_is_never_charged()
    {
        var order = OrderTests.NewOrder();
        var item = order.Items[0].Id;
        order.StartBooking(_paymentId.ToString(), _system);

        order.Confirm(item, "mock", "ABC234", _system, TicketingStatus.Issued);

        order.Items[0].AwaitsTickets.ShouldBeTrue();
        order.SettlePayment(_system).ShouldBeNull();
    }

    [Fact]
    public void A_flight_ordered_before_ticketing_was_modelled_stays_chargeable_on_confirmation()
    {
        var order = OrderTests.NewOrder();
        var item = order.Items[0].Id;
        // A row from before ADR 0036 keeps the column's default (the migration adds it as false).
        typeof(OrderItem).GetProperty(nameof(OrderItem.TicketsRequired))!.SetValue(order.Items[0], false);
        order.StartBooking(_paymentId.ToString(), _system);
        order.Confirm(item, "mock", "ABC234", _system, TicketingStatus.Pending);

        order.Items[0].AwaitsTickets.ShouldBeFalse();
        order.Status.ShouldBe(OrderStatus.Confirmed);
        order.SettlePayment(_system).ShouldBe(new PaymentSettlement.Capture(_paymentId, OrderTests.Price));
    }

    [Fact]
    public void A_hotel_has_no_ticketing_and_is_charged_on_confirmation()
    {
        var order = Order.CreateForHotel("cust-1", "key-h", Guid.NewGuid(), ItemPrice.WithoutCharges(OrderTests.Price), OrderTests.Now.AddMinutes(30), null,
            new TransitionContext(OrderTests.Now, "customer"), OrderTests.OneAdult, CancellationTerms.NonRefundable);
        var item = order.Items[0].Id;
        order.StartBooking(_paymentId.ToString(), _system);
        order.Confirm(item, "mock-hotels", "HTL-1", _system, ticketing: null);

        order.StartTicketing(item, _system).Error.ShouldBe(new OrderTransitionError.Illegal(OrderItemStatus.Confirmed, OrderItemStatus.Ticketing));
        order.Fulfil(item, ["9990000000001"], _system).Error.ShouldBe(new OrderTransitionError.Illegal(OrderItemStatus.Confirmed, OrderItemStatus.Fulfilled));
        order.Items[0].AwaitsTickets.ShouldBeFalse();
        order.Items[0].TicketsRequired.ShouldBeFalse();
        order.SettlePayment(_system).ShouldBe(new PaymentSettlement.Capture(_paymentId, OrderTests.Price));
    }

    [Fact]
    public void A_ticketed_flight_is_cancelled_through_its_supplier_not_by_a_desk_record()
    {
        var order = BookedFlight(out var item);
        order.Fulfil(item, ["9990000000001"], _system);

        order.CancelConfirmed(item, "DESK-1", _system).Error.ShouldBe(new OrderTransitionError.Illegal(OrderItemStatus.Fulfilled, OrderItemStatus.Cancelled));
        order.RequestSupplierCancellation(item, _system.At.AddMinutes(5), "Staff cancel", _system).Value.ShouldBe(OrderItemStatus.CancellationPending);
    }

    [Fact]
    public void The_supplier_cancellation_of_a_failed_flight_is_started_and_settled_once()
    {
        var order = BookedFlight(out var item);
        var lookAt = _system.At.AddMinutes(5);
        order.StartSupplierCancel(item, lookAt, _system).ShouldBeFalse(); // only a failed item
        order.StartTicketing(item, _system);
        order.FailFulfilment(item, "Not issued", _system);

        order.StartSupplierCancel(item, lookAt, _system).ShouldBeTrue();
        (order.Items[0].SupplierCancelStartedAt, order.Items[0].NextTicketingLookupAt).ShouldBe((_system.At, lookAt));
        order.SettleSupplierCancel(item, SupplierCancelOutcome.Refused, "Refused; it lapses", _system).ShouldBeTrue();
        var entries = order.Timeline.Count;
        order.SettleSupplierCancel(item, SupplierCancelOutcome.Cancelled, "Cancelled", _system).ShouldBeFalse();
        order.StartSupplierCancel(item, lookAt, _system).ShouldBeFalse();

        (order.Items[0].SupplierCancelOutcome, order.Items[0].SupplierCancelSettledAt).ShouldBe((SupplierCancelOutcome.Refused, _system.At));
        order.Timeline.Count.ShouldBe(entries);
        order.Items[0].Status.ShouldBe(OrderItemStatus.FulfilmentFailed); // a note, never a status change
    }

    [Fact]
    public void The_deadline_warning_and_the_escalation_are_each_recorded_once()
    {
        var order = BookedFlight(out var item);
        order.EscalateTicketing(item, "Escalated", _system).ShouldBeFalse(); // only while ticketing

        order.WarnTicketingDeadline(item, "Deadline near", _system).ShouldBeTrue();
        order.WarnTicketingDeadline(item, "Deadline near", _system).ShouldBeFalse();
        order.StartTicketing(item, _system);
        order.EscalateTicketing(item, "Escalated", _system).ShouldBeTrue();
        order.EscalateTicketing(item, "Escalated", _system).ShouldBeFalse();

        order.Timeline.Count(e => e.Reason is "Deadline near" or "Escalated").ShouldBe(2);
        (order.Items[0].TicketingDeadlineWarnedAt, order.Items[0].TicketingEscalatedAt).ShouldBe((_system.At, _system.At));
    }

    [Fact]
    public void A_ticketing_lookup_backs_off_without_a_timeline_entry_and_only_while_ticketing()
    {
        var order = BookedFlight(out var item);
        var next = _system.At.AddSeconds(30);
        order.RecordTicketingLookup(item, _system.At, next);
        order.Items[0].TicketingLookups.ShouldBe(0); // not in ticketing

        order.StartTicketing(item, _system);
        var entries = order.Timeline.Count;
        order.RecordTicketingLookup(item, _system.At, next);

        order.Items[0].TicketingLookups.ShouldBe(1);
        order.Items[0].NextTicketingLookupAt.ShouldBe(next);
        order.Timeline.Count.ShouldBe(entries);
    }

    private static Order BookedFlight(out Guid item)
    {
        var order = OrderTests.NewOrder();
        item = order.Items[0].Id;
        order.StartBooking(_paymentId.ToString(), _system).IsSuccess.ShouldBeTrue();
        order.Confirm(item, "mock", "ABC234", _system, TicketingStatus.Pending, _deadline).IsSuccess.ShouldBeTrue();
        return order;
    }
}
