using TravelBooking.BuildingBlocks;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>The flight order item state machine (booking-lifecycle.md): every legal and illegal transition.</summary>
public sealed class OrderTests
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 15, 9, 0, 0, TimeSpan.Zero);
    internal static readonly Money Price = new(270m, new CurrencyCode("XTS"));
    private static readonly TransitionContext _system = new(Now.AddMinutes(1), "system", "trace-1");

    // Every status an item can actually reach (Draft is transient inside CreateForFlight).
    private static readonly OrderItemStatus[] _reachable = Enum.GetValues<OrderItemStatus>().Where(s => s is not OrderItemStatus.Draft).ToArray();

    // Item-level transitions: target -> allowed sources (booking-lifecycle.md; Booking -> ManualReview for a mismatch).
    // Booking itself is order-level (StartBooking) and tested separately.
    private static readonly Dictionary<OrderItemStatus, OrderItemStatus[]> _legal = new()
    {
        [OrderItemStatus.Abandoned] = [OrderItemStatus.AwaitingPayment],
        [OrderItemStatus.PendingConfirmation] = [OrderItemStatus.Booking],
        [OrderItemStatus.ManualReview] = [OrderItemStatus.Booking, OrderItemStatus.PendingConfirmation],
        [OrderItemStatus.Confirmed] = [OrderItemStatus.Booking, OrderItemStatus.PendingConfirmation, OrderItemStatus.ManualReview],
        [OrderItemStatus.Failed] = [OrderItemStatus.Booking, OrderItemStatus.PendingConfirmation, OrderItemStatus.ManualReview],
        // ADR 0037: a flight is cancelled through its supplier (the desk record of ADR 0027 is for hotels, or after a refusal).
        [OrderItemStatus.CancellationPending] = [OrderItemStatus.Confirmed, OrderItemStatus.Fulfilled],
        [OrderItemStatus.Cancelled] = [OrderItemStatus.CancellationPending],
        [OrderItemStatus.Ticketing] = [OrderItemStatus.Confirmed], // ADR 0036
        [OrderItemStatus.Fulfilled] = [OrderItemStatus.Confirmed, OrderItemStatus.Ticketing],
        [OrderItemStatus.FulfilmentFailed] = [OrderItemStatus.Ticketing],
    };

    [Fact]
    public void A_new_flight_order_is_awaiting_payment_at_the_agreed_price_with_its_history()
    {
        var order = NewOrder();

        var item = order.Items.ShouldHaveSingleItem();
        item.Status.ShouldBe(OrderItemStatus.AwaitingPayment);
        item.AgreedPrice.ShouldBe(Price);
        item.AcceptedPriceQuoteId.ShouldBeNull();
        order.Total.ShouldBe(Price);
        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
        order.Timeline.Select(e => (e.FromStatus, e.ToStatus)).ShouldBe([(null, "Draft"), ("Draft", "AwaitingPayment")]);
        order.Timeline.ShouldAllBe(e => e.Actor == "customer" && e.CorrelationId == "trace-0" && e.OrderId == order.Id && e.ItemId == item.Id);
    }

    [Fact]
    public void An_accepted_price_change_is_kept_as_consent_evidence()
    {
        var quote = Guid.NewGuid();

        var order = Order.CreateForFlight("cust-1", "key-1", Guid.NewGuid(), ItemPrice.WithoutCharges(Price), Now.AddMinutes(30), new PriceConsent(quote, Now.AddMinutes(-2)), new TransitionContext(Now, "customer"));

        order.Items[0].AcceptedPriceQuoteId.ShouldBe(quote);
        order.Items[0].PriceAcceptedAt.ShouldBe(Now.AddMinutes(-2));
        order.Timeline[0].Reason.ShouldContain(quote.ToString());
    }

    public static TheoryData<string, string> EveryItemTransition()
    {
        var data = new TheoryData<string, string>();
        foreach (var from in _reachable)
        {
            foreach (var to in _legal.Keys.Where(to => to != from))
            {
                data.Add(from.ToString(), to.ToString());
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryItemTransition))]
    public void Only_documented_transitions_are_legal_and_each_is_recorded(string fromName, string toName)
    {
        var from = Enum.Parse<OrderItemStatus>(fromName);
        var to = Enum.Parse<OrderItemStatus>(toName);
        var order = OrderAt(from, out var item);
        var entries = order.Timeline.Count;

        var result = Apply(order, item, to);

        if (_legal[to].Contains(from))
        {
            result.Value.ShouldBe(to);
            order.Items[0].Status.ShouldBe(to);
            var entry = order.Timeline.Last();
            (entry.FromStatus, entry.ToStatus, entry.Actor, entry.CorrelationId).ShouldBe((from.ToString(), to.ToString(), "system", "trace-1"));
            order.Timeline.Count.ShouldBe(entries + 1);
        }
        else
        {
            result.Error.ShouldBe(new OrderTransitionError.Illegal(from, to));
            order.Items[0].Status.ShouldBe(from);
            order.Timeline.Count.ShouldBe(entries);
        }
    }

    [Fact]
    public void Booking_starts_for_the_whole_order_only_with_a_payment_authorization_recorded_on_the_timeline()
    {
        var order = NewOrder();

        order.StartBooking(" ", _system).Error.ShouldBe(new OrderTransitionError.MissingReference("paymentAuthorizationId"));
        order.StartBooking("auth-1", _system).Value.ShouldBe(OrderStatus.Pending);

        order.PaymentAuthorizationId.ShouldBe("auth-1");
        order.Items[0].Status.ShouldBe(OrderItemStatus.Booking);
        order.Timeline.Last().ProviderReference.ShouldBe("auth-1");
    }

    [Fact]
    public void Replaying_the_same_authorization_is_a_no_op_and_another_one_is_a_conflict()
    {
        var order = OrderAt(OrderItemStatus.PendingConfirmation, out _);
        var entries = order.Timeline.Count;

        order.StartBooking("auth-1", _system).IsSuccess.ShouldBeTrue();
        order.StartBooking("auth-2", _system).Error.ShouldBe(new OrderTransitionError.ConflictingReference("paymentAuthorizationId"));

        order.Timeline.Count.ShouldBe(entries);
        order.Items[0].Status.ShouldBe(OrderItemStatus.PendingConfirmation);
    }

    [Fact]
    public void An_abandoned_order_cannot_start_booking()
    {
        var order = OrderAt(OrderItemStatus.Abandoned, out _);

        order.StartBooking("auth-1", _system).Error.ShouldBe(new OrderTransitionError.Illegal(OrderItemStatus.Abandoned, OrderItemStatus.Booking));
    }

    [Fact]
    public void F02_an_item_whose_offer_expired_cannot_be_booked()
    {
        var order = NewOrder();

        var result = order.StartBooking("auth-1", new TransitionContext(Now.AddMinutes(30), "system"));

        result.Error.ShouldBe(new OrderTransitionError.OfferExpired(order.Items[0].Id));
        order.Items[0].Status.ShouldBe(OrderItemStatus.AwaitingPayment);
        order.PaymentAuthorizationId.ShouldBeNull();
    }

    [Fact]
    public void Re_applying_a_transition_is_a_no_op_and_adds_nothing_to_the_timeline()
    {
        var order = OrderAt(OrderItemStatus.PendingConfirmation, out var item);
        order.Confirm(item, "mock", "ABC234", _system);
        var entries = order.Timeline.Count;

        order.Confirm(item, "mock", "ABC234", _system).Value.ShouldBe(OrderItemStatus.Confirmed);

        order.Timeline.Count.ShouldBe(entries);
    }

    [Fact]
    public void A_confirmation_records_the_supplier_reference_and_a_different_one_later_is_a_conflict()
    {
        var order = OrderAt(OrderItemStatus.Booking, out var item);
        order.Confirm(item, "mock", "ABC234", _system);

        order.Confirm(item, "mock", "XYZ789", _system).Error.ShouldBe(new OrderTransitionError.ConflictingReference("supplierLocator"));
        order.Items[0].SupplierLocator.ShouldBe("ABC234");
        order.Timeline.Last().ProviderReference.ShouldBe("mock:ABC234");
    }

    [Fact]
    public void Confirmation_requires_the_supplier_locator()
    {
        var order = OrderAt(OrderItemStatus.Booking, out var item);

        order.Confirm(item, "mock", "", _system).Error.ShouldBeOfType<OrderTransitionError.MissingReference>();
        order.Items[0].Status.ShouldBe(OrderItemStatus.Booking);
    }

    [Fact]
    public void An_unknown_item_is_reported()
    {
        var order = NewOrder();

        order.Fail(Guid.NewGuid(), "x", _system).Error.ShouldBeOfType<OrderTransitionError.ItemNotFound>();
    }

    [Fact]
    public void The_order_status_is_derived_from_its_items()
    {
        Order.Derive([OrderItemStatus.Draft]).ShouldBe(OrderStatus.Draft);
        Order.Derive([OrderItemStatus.AwaitingPayment]).ShouldBe(OrderStatus.AwaitingPayment);
        Order.Derive([OrderItemStatus.Confirmed, OrderItemStatus.PendingConfirmation]).ShouldBe(OrderStatus.Pending);
        Order.Derive([OrderItemStatus.Booking]).ShouldBe(OrderStatus.Pending);
        Order.Derive([OrderItemStatus.ManualReview, OrderItemStatus.Failed]).ShouldBe(OrderStatus.Pending);
        Order.Derive([OrderItemStatus.Confirmed, OrderItemStatus.Confirmed]).ShouldBe(OrderStatus.Confirmed);
        Order.Derive([OrderItemStatus.Confirmed, OrderItemStatus.Failed]).ShouldBe(OrderStatus.PartiallyConfirmed);
        Order.Derive([OrderItemStatus.Failed, OrderItemStatus.Failed]).ShouldBe(OrderStatus.Failed);
        Order.Derive([OrderItemStatus.Abandoned]).ShouldBe(OrderStatus.Abandoned);
    }

    [Fact]
    public void Refreshing_the_offer_takes_the_new_expiry_without_a_timeline_entry()
    {
        var order = NewOrder();
        var (item, revision, entries) = (order.Items[0], order.Revision, order.Timeline.Count);

        order.RefreshOffer(item.Id, ItemPrice.WithoutCharges(Price), Now.AddMinutes(50), null, _system).IsSuccess.ShouldBeTrue();

        (item.OfferExpiresAt, item.AgreedPrice).ShouldBe((Now.AddMinutes(50), Price));
        order.Revision.ShouldBeGreaterThan(revision);
        order.Timeline.Count.ShouldBe(entries);
    }

    [Fact]
    public void F01_an_accepted_price_change_is_adopted_with_its_consent_and_recorded()
    {
        var order = NewOrder();
        var item = order.Items[0];
        var consent = new PriceConsent(Guid.NewGuid(), Now);

        order.RefreshOffer(item.Id, ItemPrice.WithoutCharges(Price with { Amount = 310.5m }), Now.AddMinutes(40), consent, _system).IsSuccess.ShouldBeTrue();

        (item.AgreedPrice.Amount, item.AcceptedPriceQuoteId, item.PriceAcceptedAt).ShouldBe((310.5m, consent.AcceptedPriceQuoteId, consent.AcceptedAt));
        order.Total.Amount.ShouldBe(310.5m);
        var entry = order.Timeline[^1];
        (entry.FromStatus, entry.ToStatus).ShouldBe(("AwaitingPayment", "AwaitingPayment"));
        entry.Reason.ShouldContain("310.5");
    }

    [Fact]
    public void F01_a_different_price_without_new_consent_is_refused()
    {
        var order = NewOrder();
        var item = order.Items[0];
        var consent = new PriceConsent(Guid.NewGuid(), Now);
        order.RefreshOffer(item.Id, ItemPrice.WithoutCharges(Price with { Amount = 300m }), Now.AddMinutes(40), consent, _system);

        order.RefreshOffer(item.Id, ItemPrice.WithoutCharges(Price with { Amount = 350m }), Now.AddMinutes(40), null, _system).Error.ShouldBeOfType<OrderTransitionError.PriceNotAccepted>();
        order.RefreshOffer(item.Id, ItemPrice.WithoutCharges(Price with { Amount = 350m }), Now.AddMinutes(40), consent, _system).Error.ShouldBeOfType<OrderTransitionError.PriceNotAccepted>();
        order.RefreshOffer(item.Id, ItemPrice.WithoutCharges(new Money(300m, new CurrencyCode("EUR"))), Now.AddMinutes(40), new PriceConsent(Guid.NewGuid(), Now), _system)
            .Error.ShouldBeOfType<OrderTransitionError.PriceNotAccepted>();
        item.AgreedPrice.Amount.ShouldBe(300m);
    }

    [Theory]
    [InlineData("Booking")]
    [InlineData("Abandoned")]
    [InlineData("Confirmed")]
    public void Only_an_item_awaiting_payment_takes_new_terms(string status)
    {
        var order = OrderAt(Enum.Parse<OrderItemStatus>(status), out var item);

        order.RefreshOffer(item, ItemPrice.WithoutCharges(Price), Now.AddMinutes(50), null, _system).Error.ShouldBeOfType<OrderTransitionError.Illegal>();
        order.RefreshOffer(Guid.NewGuid(), ItemPrice.WithoutCharges(Price), Now.AddMinutes(50), null, _system).Error.ShouldBeOfType<OrderTransitionError.ItemNotFound>();
    }

    /// <summary>One adult, no documents required, travelling in 30 days.</summary>
    internal static readonly TravellerNeeds OneAdult = new(1, 0, 0, false, DateOnly.FromDateTime(Now.UtcDateTime).AddDays(30));

    internal static readonly Guid RuleId = Guid.Parse("7e57a11e-0000-4000-8000-000000000038");

    /// <summary>The same total as <see cref="Price"/>, made of a 240 supplier price, an 18 markup and a 12 service fee (ADR 0038).</summary>
    internal static readonly ItemPrice MarkedUp = ItemPrice.Of(new Money(240m, Price.Currency), new Money(18m, Price.Currency), new Money(12m, Price.Currency), RuleId, 3);

    internal static Order NewOrder(Guid? selectedOfferId = null, TravellerNeeds? needs = null, ItemPrice? price = null) =>
        Order.CreateForFlight("cust-1", "key-1", selectedOfferId ?? Guid.NewGuid(), price ?? ItemPrice.WithoutCharges(Price), Now.AddMinutes(30), null, new TransitionContext(Now, "customer", "trace-0"), needs ?? OneAdult);

    private static Result<OrderItemStatus, OrderTransitionError> Apply(Order order, Guid item, OrderItemStatus to) => to switch
    {
        OrderItemStatus.Abandoned => order.Abandon(item, "Offer expired before payment", _system),
        OrderItemStatus.PendingConfirmation => order.AwaitConfirmation(item, "Supplier timeout", _system),
        OrderItemStatus.ManualReview => order.RequireManualReview(item, "Mismatch", _system),
        OrderItemStatus.Confirmed => order.Confirm(item, "mock", "ABC234", _system),
        OrderItemStatus.Failed => order.Fail(item, "Rejected", _system),
        OrderItemStatus.CancellationPending => order.RequestSupplierCancellation(item, Now.AddMinutes(6), "Cancellation sent to the supplier", _system),
        OrderItemStatus.Cancelled => order.ConfirmSupplierCancellation(item, "TicketsVoided", Price, _system),
        OrderItemStatus.Ticketing => order.StartTicketing(item, _system),
        OrderItemStatus.Fulfilled => order.Fulfil(item, ["9990000000001"], _system),
        OrderItemStatus.FulfilmentFailed => order.FailFulfilment(item, "Not issued", _system),
        _ => throw new ArgumentOutOfRangeException(nameof(to)),
    };

    /// <summary>An order whose item has been driven to <paramref name="status"/> by legal transitions.</summary>
    internal static Order OrderAt(OrderItemStatus status, out Guid item)
    {
        var order = NewOrder();
        item = order.Items[0].Id;
        if (status is OrderItemStatus.AwaitingPayment)
        {
            return order;
        }

        if (status is OrderItemStatus.Abandoned)
        {
            Apply(order, item, OrderItemStatus.Abandoned).IsSuccess.ShouldBeTrue();
            return order;
        }

        order.StartBooking("auth-1", _system).IsSuccess.ShouldBeTrue();

        // The legal path to each status after Booking (ADR 0027, ADR 0036).
        OrderItemStatus[] path = status switch
        {
            OrderItemStatus.Booking => [],
            OrderItemStatus.CancellationPending or OrderItemStatus.Ticketing or OrderItemStatus.Fulfilled => [OrderItemStatus.Confirmed, status],
            OrderItemStatus.Cancelled => [OrderItemStatus.Confirmed, OrderItemStatus.CancellationPending, status],
            OrderItemStatus.FulfilmentFailed => [OrderItemStatus.Confirmed, OrderItemStatus.Ticketing, status],
            _ => [status],
        };
        foreach (var step in path)
        {
            Apply(order, item, step).IsSuccess.ShouldBeTrue();
        }

        return order;
    }
}
