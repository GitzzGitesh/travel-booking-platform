using System.Text.Json;
using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Orders.Endpoints;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>
/// What the customer sees of their trip (CUS-16, CUS-19; F-68): a flight's ticket numbers only while it is ticketed and
/// stands, the e-ticket confirmation's ticket numbers, and the order's refunds in the customer's words, with no amount
/// before approval and never a rejected case or staff details.
/// </summary>
public sealed class CustomerOrderViewTests
{
    private static readonly DateTimeOffset _now = OrderTests.Now.AddMinutes(1);
    private static readonly CurrencyCode _xts = OrderTests.Price.Currency;
    private static readonly TransitionContext _system = new(_now, "system", "trace-v");

    [Fact]
    public void Issued_ticket_numbers_empty_unless_fulfilled_or_cancelling_ticketed()
    {
        var order = Booked();
        var item = order.Items[0];
        item.IssuedTicketNumbers.ShouldBeEmpty(); // awaiting its tickets

        order.StartTicketing(item.Id, _system);
        order.Fulfil(item.Id, ["9990000000001", "9990000000002"], _system).IsSuccess.ShouldBeTrue();
        item.IssuedTicketNumbers.ShouldBe(["9990000000001", "9990000000002"]);

        order.RequestSupplierCancellation(item.Id, _now.AddMinutes(6), "Cancellation sent to the supplier", _system).IsSuccess.ShouldBeTrue();
        item.IssuedTicketNumbers.ShouldBe(["9990000000001", "9990000000002"]); // the booking stands until the supplier cancels

        order.ConfirmSupplierCancellation(item.Id, "TicketsVoided", OrderTests.Price, _system).IsSuccess.ShouldBeTrue();
        item.IssuedTicketNumbers.ShouldBeEmpty(); // cancelled: not tickets to travel on

        var failed = Booked();
        failed.StartTicketing(failed.Items[0].Id, _system);
        failed.FailFulfilment(failed.Items[0].Id, "Not issued", _system).IsSuccess.ShouldBeTrue();
        failed.Items[0].IssuedTicketNumbers.ShouldBeEmpty();
    }

    [Fact]
    public async Task Settled_event_carries_ticket_numbers()
    {
        var order = Booked();
        order.StartTicketing(order.Items[0].Id, _system);
        order.Fulfil(order.Items[0].Id, ["9990000000001"], _system).IsSuccess.ShouldBeTrue();
        var store = new FakeStore();

        OrderSettlement.Publish(store, order, _system);
        (await store.TrySaveAsync(CancellationToken.None)).ShouldBeTrue();

        var settled = store.Published.OfType<OrderBookingSettled>().ShouldHaveSingleItem();
        var item = settled.Items.ShouldNotBeNull().ShouldHaveSingleItem();
        (item.Product, item.BookingReference).ShouldBe(("Flight", "ABC234"));
        item.TicketNumbers.ShouldBe(["9990000000001"]);
    }

    [Fact]
    public void F68_rejected_case_is_omitted_and_amount_hidden_before_approval()
    {
        var pending = RefundOf(80m);
        var rejected = RefundOf(50m);
        rejected.Reject("staff-2", "Not due", _now).ShouldBeNull();
        var approved = RefundOf(40m);
        approved.Approve("staff-2", "account-b", "TICKET-2", _now).ShouldBeNull();
        var nothing = RefundOf(0m);

        var summaries = RefundSummaryResponse.For([pending, rejected, approved, nothing]);

        summaries.Select(s => (s.RefundId, s.Status, s.Amount?.Amount)).ShouldBe([
            (pending.Id, "Processing", null),
            (approved.Id, "Processing", "40.0000"),
            (nothing.Id, "NoRefund", "0.0000"),
        ]);
        var json = JsonSerializer.Serialize(summaries, JsonSerializerOptions.Web);
        json.ShouldNotContain("TICKET"); // the staff reasons
        json.ShouldNotContain("staff-");
        // Field names, not the whole text: the refund ids are random GUIDs, whose hex digits can spell "fee".
        var fields = PropertyNamesOf(JsonDocument.Parse(json).RootElement).ToList();
        fields.ShouldNotBeEmpty();
        fields.ShouldNotContain(name => name.Contains("fee", StringComparison.OrdinalIgnoreCase));
        fields.ShouldNotContain(name => name.Contains("supplier", StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<string> PropertyNamesOf(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => PropertyNamesOf(p.Value).Prepend(p.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(PropertyNamesOf),
        _ => [],
    };

    [Fact]
    public void Refund_failed_is_delayed()
    {
        var failed = RefundOf(40m);
        failed.Approve("staff-2", "account-b", "TICKET-2", _now).ShouldBeNull();
        failed.Settle(refunded: false, _now.AddHours(1)).ShouldBeTrue();
        var refunded = RefundOf(30m);
        refunded.Approve("staff-2", "account-b", "TICKET-3", _now).ShouldBeNull();
        refunded.Settle(refunded: true, _now.AddHours(2)).ShouldBeTrue();

        var summaries = RefundSummaryResponse.For([failed, refunded]);

        summaries.Select(s => (s.Status, s.Amount?.Amount, s.RefundedAt)).ShouldBe([
            ("Delayed", "40.0000", null),
            ("Refunded", "30.0000", (DateTimeOffset?)_now.AddHours(2)),
        ]);
    }

    [Fact]
    public void F43_a_failed_refund_paid_again_under_a_later_case_is_not_shown_as_delayed()
    {
        var failed = RefundOf(40m);
        failed.Approve("staff-2", "account-b", "TICKET-2", _now).ShouldBeNull();
        failed.Settle(refunded: false, _now.AddHours(1)).ShouldBeTrue();
        // The items are already cancelled, so the replacement is a goodwill refund of the same amount.
        var again = RefundCase.Open(failed.OrderId, Guid.NewGuid(), RefundCaseKind.Goodwill, [], new Money(40m, _xts), null, new Money(0m, _xts), null, "TICKET-4",
            "staff-1", "account-a", $"key-{Guid.NewGuid():N}", "fingerprint", _now.AddHours(2));
        again.Approve("staff-2", "account-b", "TICKET-5", _now.AddHours(2)).ShouldBeNull();

        RefundSummaryResponse.For([failed, again]).Select(s => (s.RefundId, s.Status)).ShouldBe([(again.Id, "Processing")]);

        again.Settle(refunded: true, _now.AddHours(3)).ShouldBeTrue();
        RefundSummaryResponse.For([failed, again]).Select(s => (s.RefundId, s.Status, s.Amount?.Amount)).ShouldBe([(again.Id, "Refunded", "40.0000")]);
    }

    private static Order Booked()
    {
        var order = OrderTests.NewOrder();
        order.StartBooking(Guid.NewGuid().ToString(), _system);
        order.Confirm(order.Items[0].Id, "mock", "ABC234", _system, TicketingStatus.Pending, _now.AddHours(24)).IsSuccess.ShouldBeTrue();
        return order;
    }

    private static RefundCase RefundOf(decimal amount) =>
        RefundCase.Open(Guid.NewGuid(), Guid.NewGuid(), RefundCaseKind.Cancellation, [Guid.NewGuid()], new Money(amount, _xts), new Money(amount, _xts), new Money(5m, _xts),
            "DESK-1", "TICKET-1", "staff-1", "account-a", $"key-{Guid.NewGuid():N}", "fingerprint", _now);
}
