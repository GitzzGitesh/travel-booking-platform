using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Orders.Endpoints;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>
/// Staff flight cancellation at the supplier (ADR 0037): CancellationPending is saved before the call and settled by the
/// supplier (cancelled, refused) or a lookup; the booking stands meanwhile, so the payment waits and the customer sees what
/// it was. The refund case awaits the supplier, holds its money without a time limit, and cannot be decided until ready.
/// </summary>
public sealed class OrderCancellationTests
{
    private static readonly Guid _paymentId = Guid.NewGuid();
    private static readonly DateTimeOffset _now = OrderTests.Now.AddMinutes(1);
    private readonly TransitionContext _staff = new(_now, "staff:1", "trace-c");

    [Fact]
    public void Requesting_saves_the_attempt_with_its_lookup_time_and_fresh_counters()
    {
        var order = Ticketed(out var item);
        var lookAt = _now.AddMinutes(5);

        order.RequestSupplierCancellation(item, lookAt, "Cancellation sent", _staff).Value.ShouldBe(OrderItemStatus.CancellationPending);

        var it = order.Items[0];
        (it.CancellationRequestedAt, it.SupplierCancelStartedAt, it.NextTicketingLookupAt, it.TicketingLookups).ShouldBe((_now, _now, lookAt, 0));
        order.Timeline[^1].ProviderReference.ShouldBe("mock:ABC234");
        order.RequestSupplierCancellation(item, lookAt, "Again", _staff).Error
            .ShouldBe(new OrderTransitionError.Illegal(OrderItemStatus.CancellationPending, OrderItemStatus.CancellationPending));
    }

    [Fact]
    public void Only_a_flight_booked_with_a_supplier_can_be_cancelled_through_it()
    {
        var unbooked = OrderTests.NewOrder();
        unbooked.RequestSupplierCancellation(unbooked.Items[0].Id, _now, "x", _staff).Error
            .ShouldBe(new OrderTransitionError.Illegal(OrderItemStatus.AwaitingPayment, OrderItemStatus.CancellationPending));

        var hotel = Hotel();
        hotel.RequestSupplierCancellation(hotel.Items[0].Id, _now, "x", _staff).IsSuccess.ShouldBeFalse();

        var ticketing = Booked(out var item);
        ticketing.StartTicketing(item, _staff);
        ticketing.RequestSupplierCancellation(item, _now, "x", _staff).Error
            .ShouldBe(new OrderTransitionError.Illegal(OrderItemStatus.Ticketing, OrderItemStatus.CancellationPending));
    }

    [Fact]
    public void A_confirmed_cancellation_records_what_the_supplier_did_and_refunds()
    {
        var order = Pending(Ticketed(out var item), item);

        order.ConfirmSupplierCancellation(item, "TicketsRefunded", new Money(216m, OrderTests.Price.Currency), _staff).Value.ShouldBe(OrderItemStatus.Cancelled);

        var it = order.Items[0];
        (it.SupplierCancellationKind, it.SupplierRefundAmount, it.SupplierCancelOutcome).ShouldBe(("TicketsRefunded", 216m, SupplierCancelOutcome.Cancelled));
        order.Status.ShouldBe(OrderStatus.Cancelled);
        order.ConfirmSupplierCancellation(item, "TicketsRefunded", null, _staff).IsSuccess.ShouldBeFalse(); // settled once
    }

    [Fact]
    public void A_refund_in_another_currency_is_not_taken_as_stated()
    {
        var order = Pending(Ticketed(out var item), item);

        order.ConfirmSupplierCancellation(item, "TicketsVoided", new Money(270m, new CurrencyCode("EUR")), _staff);

        order.Items[0].SupplierRefundAmount.ShouldBeNull();
        order.Timeline[^1].Reason.ShouldContain("not the agreed currency");
    }

    [Fact]
    public void A_refused_ticketed_flight_stands_and_may_then_be_recorded_from_the_desk()
    {
        var order = Pending(Ticketed(out var item), item);
        order.CancelConfirmed(item, "DESK-1", _staff).IsSuccess.ShouldBeFalse();

        order.RefuseSupplierCancellation(item, "The supplier refused", _staff.At.AddMinutes(5), _staff).Value.ShouldBe(OrderItemStatus.Fulfilled);

        order.Items[0].SupplierRefusedCancellation.ShouldBeTrue();
        order.Status.ShouldBe(OrderStatus.Confirmed);
        order.CancelConfirmed(item, "DESK-1", _staff).Value.ShouldBe(OrderItemStatus.Cancelled);
    }

    [Fact]
    public void A_refused_flight_never_ticketed_is_cancelled_as_it_lapses_and_is_never_ticketed()
    {
        var order = Pending(Booked(out var item), item);

        order.RefuseSupplierCancellation(item, "The supplier refused", _staff.At.AddMinutes(5), _staff).Value.ShouldBe(OrderItemStatus.Cancelled);

        order.Items[0].AwaitsTickets.ShouldBeFalse();
        order.StartTicketing(item, _staff).IsSuccess.ShouldBeFalse();
        order.Timeline[^1].Reason.ShouldContain("lapses");
    }

    [Fact]
    public void Settlement_waits_while_the_cancellation_is_pending_and_then_releases_a_never_charged_hold()
    {
        var order = Pending(Booked(out var item), item);

        order.SettlePayment(_staff).ShouldBeNull();

        order.ConfirmSupplierCancellation(item, "BookingCancelled", null, _staff);
        order.SettlePayment(_staff).ShouldBe(new PaymentSettlement.Release(_paymentId));
        order.Timeline[^1].Reason.ShouldContain("cancelled before it was charged");
    }

    [Fact]
    public void The_customer_and_the_order_see_a_pending_cancellation_as_what_it_was()
    {
        var ticketed = Pending(Ticketed(out var item), item);
        (ticketed.Status, OrderResponse.CustomerStatus(ticketed.Items[0])).ShouldBe((OrderStatus.Confirmed, "Confirmed"));

        var awaiting = Pending(Booked(out var other), other);
        (awaiting.Status, OrderResponse.CustomerStatus(awaiting.Items[0])).ShouldBe((OrderStatus.Pending, "PendingConfirmation"));
    }

    [Fact]
    public void A_resend_and_the_escalation_are_recorded_only_while_pending_and_the_escalation_once()
    {
        var order = Pending(Ticketed(out var item), item);
        var later = _now.AddMinutes(10);

        order.RetrySupplierCancellation(item, later, "Sent again", _staff).ShouldBeTrue();
        order.Items[0].NextTicketingLookupAt.ShouldBe(later);
        order.EscalateSupplierCancellation(item, "Alert", _staff).ShouldBeTrue();
        order.EscalateSupplierCancellation(item, "Alert", _staff).ShouldBeFalse();

        order.ConfirmSupplierCancellation(item, "TicketsVoided", OrderTests.Price, _staff);
        order.RetrySupplierCancellation(item, later, "Sent again", _staff).ShouldBeFalse();
    }

    [Fact]
    public void An_awaiting_case_holds_its_money_without_limit_and_cannot_be_decided()
    {
        var refundCase = Awaiting(hold: 270m);
        var muchLater = _now + RefundCase.ApprovalWindow + TimeSpan.FromDays(30);

        refundCase.HoldsRefundable(muchLater).ShouldBeTrue();
        refundCase.Approve("staff-2", "account-b", "TICKET-1", _now).ShouldBe(RefundCaseRefusal.AwaitingSupplier);
        refundCase.Reject("staff-2", "TICKET-1", _now).ShouldBe(RefundCaseRefusal.AwaitingSupplier);
        refundCase.Settle(true, _now).ShouldBeFalse();
    }

    [Fact]
    public void A_ready_case_is_approvable_within_a_window_that_starts_when_it_became_ready()
    {
        var refundCase = Awaiting(hold: 270m);
        var ready = _now.AddDays(10);

        refundCase.Ready(new Money(300m, OrderTests.Price.Currency), null, null, ready).ShouldBeFalse(); // never above the hold
        refundCase.Ready(new Money(216m, OrderTests.Price.Currency), new Money(216m, OrderTests.Price.Currency), "mock:ABC234", ready).ShouldBeTrue();

        (refundCase.Status, refundCase.AmountValue, refundCase.ReadyAt).ShouldBe((RefundCaseStatus.PendingApproval, 216m, (DateTimeOffset?)ready));
        refundCase.Ready(new Money(1m, OrderTests.Price.Currency), null, null, ready).ShouldBeFalse(); // once
        refundCase.Approve("staff-2", "account-b", "TICKET-1", ready + RefundCase.ApprovalWindow).ShouldBeNull();
    }

    [Fact]
    public void Nothing_to_refund_closes_the_case_at_once()
    {
        var refundCase = Awaiting(hold: 0m);

        refundCase.Ready(new Money(0m, OrderTests.Price.Currency), null, null, _now).ShouldBeTrue();

        (refundCase.Status, refundCase.SettledAt).ShouldBe((RefundCaseStatus.NoRefund, (DateTimeOffset?)_now));
    }

    [Fact]
    public void Whoever_recorded_the_suppliers_refund_cannot_approve_it()
    {
        var refundCase = Awaiting(hold: 270m);
        refundCase.Ready(new Money(200m, OrderTests.Price.Currency), new Money(200m, OrderTests.Price.Currency), "STMT-1", _now,
            new RefundStatement("staff-3", "account-c", "key-s", "fp"));

        refundCase.Approve("staff-3", "account-x", "TICKET-1", _now).ShouldBe(RefundCaseRefusal.SelfApproval);
        refundCase.Approve("staff-9", "ACCOUNT-C", "TICKET-1", _now).ShouldBe(RefundCaseRefusal.SelfApproval);
        refundCase.Approve("staff-2", "account-b", "TICKET-1", _now).ShouldBeNull();
    }

    [Fact]
    public void A_refusal_closes_the_awaiting_case_with_nothing_held()
    {
        var refundCase = Awaiting(hold: 270m);

        refundCase.CloseAsRefused("system:supplier-cancel", "Refused", _now).ShouldBeTrue();

        (refundCase.Status, refundCase.AmountValue, refundCase.HoldsRefundable(_now)).ShouldBe((RefundCaseStatus.Rejected, 0m, false));
        refundCase.CloseAsRefused("system:supplier-cancel", "Refused", _now).ShouldBeFalse();
    }

    private RefundCase Awaiting(decimal hold) =>
        RefundCase.OpenAwaitingSupplier(Guid.NewGuid(), _paymentId, [Guid.NewGuid()], new Money(hold, OrderTests.Price.Currency), new Money(0, OrderTests.Price.Currency),
            "TICKET-1", "staff-1", "account-a", "key-1", "fp-1", _now);

    private Order Pending(Order order, Guid item)
    {
        order.RequestSupplierCancellation(item, _now.AddMinutes(5), "Cancellation sent", _staff).IsSuccess.ShouldBeTrue();
        return order;
    }

    private Order Booked(out Guid item)
    {
        var order = OrderTests.NewOrder();
        item = order.Items[0].Id;
        order.StartBooking(_paymentId.ToString(), _staff).IsSuccess.ShouldBeTrue();
        order.Confirm(item, "mock", "ABC234", _staff, TicketingStatus.Pending, _now.AddHours(24)).IsSuccess.ShouldBeTrue();
        return order;
    }

    private Order Ticketed(out Guid item)
    {
        var order = Booked(out item);
        order.Fulfil(item, ["9990000000001"], _staff).IsSuccess.ShouldBeTrue();
        order.SettlePayment(_staff).ShouldNotBeNull();
        return order;
    }

    private Order Hotel()
    {
        var order = Order.CreateForHotel("cust-1", "key-h", Guid.NewGuid(), ItemPrice.WithoutCharges(OrderTests.Price), OrderTests.Now.AddMinutes(30), null,
            new TransitionContext(OrderTests.Now, "customer"), OrderTests.OneAdult, CancellationTerms.NonRefundable);
        order.StartBooking(_paymentId.ToString(), _staff);
        order.Confirm(order.Items[0].Id, "mock-hotels", "HTL-1", _staff, ticketing: null);
        return order;
    }
}
