using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>
/// Issuing the tickets of booked flights (ADR 0036, F-16, F-18, F-19, F-45): asked for once, never again after an
/// unknown outcome (looked up by our reference instead); charged only once ticketed; when they were definitely not
/// issued, the booking is cancelled at the supplier and only then is the hold released.
/// </summary>
public sealed class FlightTicketingTests
{
    private static readonly Guid _paymentId = Guid.NewGuid();
    private readonly FakeTimeProvider _clock = new(OrderTests.Now.AddMinutes(1));
    private readonly StubBookings _flights = new();
    private readonly FakeStore _store = new();
    private Order _order = OrderTests.NewOrder();

    public FlightTicketingTests()
    {
        Booked();
    }

    // The order booked and awaiting its tickets; with a price made up of a markup and a fee when one is given (ADR 0038).
    private void Booked(ItemPrice? price = null)
    {
        if (price is not null)
        {
            _store.Orders.Remove(_order);
            _order = OrderTests.NewOrder(price: price);
        }

        _order.StartBooking(_paymentId.ToString(), Context());
        _order.Confirm(ItemId, "mock", "ABC234", Context(), TicketingStatus.Pending, _clock.GetUtcNow().AddHours(24)).IsSuccess.ShouldBeTrue();
        _store.Orders.Add(_order);
    }

    [Fact]
    public async Task F08_tickets_are_asked_for_at_most_the_supplier_net_price_and_charged_at_the_customer_total()
    {
        Booked(OrderTests.MarkedUp);
        _flights.TicketingThrows = true;

        await Issue();
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Booked, "mock", "ABC234", FlightTicketingStatus.Issued, TicketNumbers: ["9990000000001"]);
        _clock.Advance(TimeSpan.FromMinutes(6));
        await Run();

        _flights.TicketingPrices.ShouldBe([OrderTests.MarkedUp.Supplier]); // 240: never the 270 total
        _flights.LookupPrices.ShouldBe([OrderTests.MarkedUp.Supplier]);
        Item.Status.ShouldBe(OrderItemStatus.Fulfilled);
        _store.Published.OfType<OrderPaymentCaptureRequested>().ShouldHaveSingleItem().Amount.ShouldBe(OrderTests.MarkedUp.Total);
    }

    private Guid ItemId => _order.Items[0].Id;

    private OrderItem Item => _order.Items[0];

    [Fact]
    public async Task Issued_tickets_fulfil_the_flight_and_charge_it_once()
    {
        _flights.NextTicketing = new FlightTicketingResult(FlightTicketingOutcome.Issued, ["9990000000001"]);

        await Issue();
        await Issue(); // nothing awaits tickets any more

        Item.Status.ShouldBe(OrderItemStatus.Fulfilled);
        Item.TicketNumbers.ShouldBe("9990000000001");
        _flights.Ticketed.ShouldBe([ItemId.ToString()]);
        var capture = _store.Published.OfType<OrderPaymentCaptureRequested>().ShouldHaveSingleItem();
        (capture.PaymentId, capture.Amount).ShouldBe((_paymentId, OrderTests.Price));
        _store.Published.OfType<OrderBookingSettled>().ShouldHaveSingleItem().Outcome.ShouldBe(BookingOutcome.Confirmed);
    }

    [Fact]
    public async Task Ticketing_is_saved_before_the_call_so_a_request_that_lost_the_race_sends_nothing()
    {
        _store.FailNextSaves = 1;

        await Issue();

        _flights.Ticketed.ShouldBeEmpty();
        _store.Published.ShouldBeEmpty();
    }

    [Fact]
    public async Task F16_tickets_refused_cancel_the_booking_once_and_only_then_release_the_hold()
    {
        _flights.NextTicketing = new FlightTicketingResult(FlightTicketingOutcome.NotIssued, [], "The supplier refused to issue the tickets");

        await Issue();

        Item.Status.ShouldBe(OrderItemStatus.FulfilmentFailed);
        _order.Status.ShouldBe(OrderStatus.Pending); // the booking still stands at the supplier
        _store.Published.ShouldBeEmpty();

        await Run();
        await Run();

        _flights.Cancelled.ShouldBe([ItemId.ToString()]);
        (Item.SupplierCancelOutcome, _order.Status).ShouldBe((SupplierCancelOutcome.Cancelled, OrderStatus.Failed));
        _store.Published.OfType<OrderPaymentCaptureRequested>().ShouldBeEmpty();
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldHaveSingleItem().PaymentId.ShouldBe(_paymentId);
        _store.Published.OfType<OrderBookingSettled>().ShouldHaveSingleItem().Outcome.ShouldBe(BookingOutcome.NotBooked);
        _flights.Ticketed.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_supplier_that_will_not_cancel_an_unticketed_booking_lets_it_lapse_and_the_hold_is_released()
    {
        _flights.NextTicketing = new FlightTicketingResult(FlightTicketingOutcome.NotIssued, []);
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.NotCancelled);

        await Issue();
        await Run();

        Item.SupplierCancelOutcome.ShouldBe(SupplierCancelOutcome.Refused);
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_supplier_cancellation_whose_start_could_not_be_saved_is_never_sent()
    {
        _flights.NextTicketing = new FlightTicketingResult(FlightTicketingOutcome.NotIssued, []);
        await Issue();
        _store.FailNextSaves = 1;

        await Run();

        _flights.Cancelled.ShouldBeEmpty();
        Item.SupplierCancelStartedAt.ShouldNotBeNull(); // only in memory: the fake keeps the instance, a real store drops it
    }

    [Fact]
    public async Task F18_an_unknown_outcome_is_never_sent_again_and_a_lookup_that_finds_the_tickets_charges_them()
    {
        _flights.TicketingThrows = true; // anything escaping Flights may hide issued tickets: unknown

        await Issue();

        Item.Status.ShouldBe(OrderItemStatus.Ticketing);
        _order.Timeline.Last().Reason.ShouldContain("never sent again");
        _store.Published.ShouldBeEmpty();

        _clock.Advance(TimeSpan.FromMinutes(2));
        await Run();
        _flights.LookedUp.ShouldBeEmpty(); // inside the lookup window: the supplier may still be answering

        _flights.NextLookup = Found(FlightTicketingStatus.Issued);
        _clock.Advance(TimeSpan.FromMinutes(4));
        await Run();

        Item.Status.ShouldBe(OrderItemStatus.Fulfilled);
        _flights.Ticketed.Count.ShouldBe(1);
        _flights.LookedUp.ShouldBe([ItemId.ToString()]);
        _store.Published.OfType<OrderPaymentCaptureRequested>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Still_unticketed_inside_the_window_proves_nothing_and_looks_again_later()
    {
        await UnknownTicketing();
        _flights.NextLookup = Found(FlightTicketingStatus.Pending);

        _clock.Advance(TimeSpan.FromMinutes(6));
        await Run();
        await Run(); // backing off: not due yet

        Item.Status.ShouldBe(OrderItemStatus.Ticketing);
        Item.TicketingLookups.ShouldBe(1);
        Item.NextTicketingLookupAt.ShouldBe(_clock.GetUtcNow().AddSeconds(30));
        _flights.LookedUp.Count.ShouldBe(1);
        _store.Published.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(FlightBookingStatus.Booked)] // still unticketed
    [InlineData(FlightBookingStatus.NotFound)] // lapsed or gone
    [InlineData(FlightBookingStatus.Cancelled)]
    public async Task F19_no_tickets_after_the_conclusive_window_fail_the_flight_then_its_booking_is_cancelled_and_the_hold_released(FlightBookingStatus found)
    {
        await UnknownTicketing();
        _flights.NextLookup = found is FlightBookingStatus.Booked ? Found(FlightTicketingStatus.Pending) : new FlightBookingResult(found, "mock", "ABC234");

        _clock.Advance(TimeSpan.FromMinutes(16));
        await Run();

        Item.Status.ShouldBe(OrderItemStatus.FulfilmentFailed);
        _flights.Cancelled.ShouldBe([ItemId.ToString()]); // the same run cancels the booking
        Item.SupplierCancelOutcome.ShouldBe(SupplierCancelOutcome.Cancelled);
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldHaveSingleItem();
        _store.Published.OfType<OrderPaymentCaptureRequested>().ShouldBeEmpty();
        _flights.Ticketed.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_lookup_that_never_settles_escalates_once_after_its_limit()
    {
        await UnknownTicketing();
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Unknown, "mock");

        for (var i = 0; i < 6; i++)
        {
            _clock.Advance(TimeSpan.FromHours(5));
            await Run();
        }

        _order.Timeline.Count(e => e.Reason.Contains("still unknown after its limit", StringComparison.Ordinal)).ShouldBe(1);
        Item.TicketingEscalatedAt.ShouldNotBeNull();
        Item.Status.ShouldBe(OrderItemStatus.Ticketing);
        _store.Published.ShouldBeEmpty();
    }

    [Fact]
    public async Task F45_an_unknown_cancellation_is_looked_up_and_sent_again_only_while_the_booking_is_active()
    {
        await FailedWithUnknownCancel();
        await Run(); // inside the window: nothing sent, nothing looked up
        _flights.Cancelled.Count.ShouldBe(1);

        _flights.NextLookup = Found(FlightTicketingStatus.Pending);
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Cancelled, "BookingCancelled", null, null);
        _clock.Advance(TimeSpan.FromMinutes(6));
        await Run();

        _flights.Cancelled.Count.ShouldBe(2); // the lookup showed it still active
        Item.SupplierCancelOutcome.ShouldBe(SupplierCancelOutcome.Cancelled);
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task F45_an_unknown_cancellation_found_cancelled_is_settled_without_sending_again()
    {
        await FailedWithUnknownCancel();

        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Cancelled, "mock", "ABC234");
        _clock.Advance(TimeSpan.FromMinutes(6));
        await Run();

        _flights.Cancelled.Count.ShouldBe(1);
        Item.SupplierCancelOutcome.ShouldBe(SupplierCancelOutcome.Cancelled);
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Tickets_found_after_the_failure_are_voided_by_cancelling_again_and_never_charged()
    {
        await FailedWithUnknownCancel();

        _flights.NextLookup = Found(FlightTicketingStatus.Issued);
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Cancelled, "TicketsVoided", null, null);
        _clock.Advance(TimeSpan.FromMinutes(6));
        await Run();

        _flights.Cancelled.Count.ShouldBe(2);
        _order.Timeline.ShouldContain(e => e.Reason.Contains("tickets issued after ticketing was concluded failed", StringComparison.Ordinal));
        (Item.Status, Item.SupplierCancelOutcome).ShouldBe((OrderItemStatus.FulfilmentFailed, SupplierCancelOutcome.Cancelled));
        _store.Published.OfType<OrderPaymentCaptureRequested>().ShouldBeEmpty();
    }

    [Fact]
    public async Task Tickets_the_supplier_will_not_cancel_go_to_a_person_and_are_never_charged()
    {
        await FailedWithUnknownCancel();

        _flights.NextLookup = Found(FlightTicketingStatus.Issued);
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.NotCancelled);
        _clock.Advance(TimeSpan.FromMinutes(6));
        await Run();

        Item.SupplierCancelOutcome.ShouldBe(SupplierCancelOutcome.Unresolved);
        _store.Published.OfType<OrderPaymentCaptureRequested>().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_cancellation_still_unknown_after_its_limit_from_the_failure_goes_to_a_person()
    {
        await FailedWithUnknownCancel();
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Unknown, "mock");

        _clock.Advance(TimeSpan.FromHours(23));
        await Run();
        Item.SupplierCancelSettledAt.ShouldBeNull(); // under 24 hours since the failure
        Item.NextTicketingLookupAt.ShouldBe(_clock.GetUtcNow().AddSeconds(30));

        _clock.Advance(TimeSpan.FromHours(1.1));
        await Run();

        Item.SupplierCancelOutcome.ShouldBe(SupplierCancelOutcome.Unresolved);
        _flights.Cancelled.Count.ShouldBe(1);
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Late_tickets_from_the_issue_call_after_the_flight_was_failed_are_alerted_never_charged()
    {
        // A slow issue call returns issued tickets after the Worker concluded failure meanwhile.
        _flights.NextTicketing = new FlightTicketingResult(FlightTicketingOutcome.Issued, ["9990000000001"]);
        _flights.DuringTicketing = () => _order.FailFulfilment(ItemId, "Concluded not issued", Context());

        await Issue();

        Item.Status.ShouldBe(OrderItemStatus.FulfilmentFailed);
        _store.Published.OfType<OrderPaymentCaptureRequested>().ShouldBeEmpty();
        _order.Timeline.Last().Reason.ShouldContain("issued tickets after ticketing was concluded failed");
    }

    [Fact]
    public async Task A_flight_confirmed_outside_checkout_is_ticketed_by_the_worker_once_booking_is_well_past()
    {
        await Run();
        _flights.Ticketed.ShouldBeEmpty(); // checkout may still be issuing it

        _clock.Advance(TimeSpan.FromMinutes(5));
        await Run();

        _flights.Ticketed.ShouldBe([ItemId.ToString()]);
        Item.Status.ShouldBe(OrderItemStatus.Fulfilled);
    }

    [Fact]
    public async Task The_ticketing_deadline_alert_is_raised_once()
    {
        await UnknownTicketing();
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Unknown, "mock");

        _clock.Advance(TimeSpan.FromHours(22.5)); // inside the two hours before the deadline
        await Run();
        _clock.Advance(TimeSpan.FromMinutes(31));
        await Run();

        _order.Timeline.Count(e => e.Reason.Contains("ticketing deadline is near", StringComparison.Ordinal)).ShouldBe(1);
        Item.TicketingDeadlineWarnedAt.ShouldNotBeNull();
        Item.Status.ShouldBe(OrderItemStatus.Ticketing);
    }

    [Fact]
    public async Task The_job_works_each_order_on_its_list_and_survives_a_failing_one()
    {
        _store.TicketingWork = [Guid.NewGuid(), _order.Id];
        var services = new ServiceCollection()
            .AddScoped(_ => Ticketing())
            .BuildServiceProvider();
        _store.FindThrowsFor = _store.TicketingWork[0];
        _clock.Advance(TimeSpan.FromMinutes(5));

        var handled = await new WatchTicketingJob(_store, services.GetRequiredService<IServiceScopeFactory>(), _clock,
            Options.Create(new TicketingOptions()), NullLogger<WatchTicketingJob>.Instance).RunOnceAsync(CancellationToken.None);

        handled.ShouldBe(2);
        Item.Status.ShouldBe(OrderItemStatus.Fulfilled);
        _store.WorkAskedWith.ShouldBe((_clock.GetUtcNow(), _clock.GetUtcNow().AddMinutes(-5), _clock.GetUtcNow().AddHours(2)));
    }

    private Task Issue() => Ticketing().IssueAsync(_order, Context(), CancellationToken.None);

    private Task Run() => Ticketing().RunAsync(_order.Id, CancellationToken.None);

    private async Task UnknownTicketing()
    {
        _flights.NextTicketing = new FlightTicketingResult(FlightTicketingOutcome.Unknown, []);
        await Issue();
        Item.Status.ShouldBe(OrderItemStatus.Ticketing);
    }

    // Refused tickets, then a supplier cancellation whose outcome is unknown (sent once).
    private async Task FailedWithUnknownCancel()
    {
        _flights.NextTicketing = new FlightTicketingResult(FlightTicketingOutcome.NotIssued, []);
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Unknown);
        await Issue();
        await Run();
        _flights.Cancelled.Count.ShouldBe(1);
        Item.SupplierCancelSettledAt.ShouldBeNull();
        _store.Published.ShouldBeEmpty(); // nothing released while the booking may still stand
    }

    private static FlightBookingResult Found(FlightTicketingStatus ticketing) =>
        new(FlightBookingStatus.Booked, "mock", "ABC234", ticketing, TicketNumbers: ticketing is FlightTicketingStatus.Issued ? ["9990000000001"] : null);

    private FlightTicketing Ticketing() =>
        new(_store, _flights, new FlightCancellations(_store, new FakeRefundCaseStore(), new FakeCancellationRequestStore(), _flights, Options.Create(new TicketingOptions()),
            Options.Create(new RefundOptions()), NullLogger<FlightCancellations>.Instance), _clock, Options.Create(new TicketingOptions()), NullLogger<FlightTicketing>.Instance);

    private TransitionContext Context() => new(_clock.GetUtcNow(), "customer:cust-1", "trace-t");

    private sealed class FakeStore : IOrderStore
    {
        private readonly List<IIntegrationEvent> _pending = [];

        public List<Order> Orders { get; } = [];

        public List<IIntegrationEvent> Published { get; } = [];

        public int FailNextSaves { get; set; }

        public List<Guid> TicketingWork { get; set; } = [];

        public Guid? FindThrowsFor { get; set; }

        public Task<Order?> FindAsync(Guid orderId, CancellationToken cancellationToken) =>
            orderId == FindThrowsFor ? throw new InvalidOperationException("database down") : Task.FromResult(Orders.SingleOrDefault(o => o.Id == orderId));

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken)
        {
            if (FailNextSaves > 0)
            {
                FailNextSaves--;
                _pending.Clear();
                return Task.FromResult(false);
            }

            Published.AddRange(_pending);
            _pending.Clear();
            return Task.FromResult(true);
        }

        public void Publish<TEvent>(TEvent integrationEvent, string? correlationId)
            where TEvent : IIntegrationEvent => _pending.Add(integrationEvent);

        public (DateTimeOffset Now, DateTimeOffset StartedBefore, DateTimeOffset DeadlineBefore)? WorkAskedWith { get; private set; }

        public Task<IReadOnlyList<Guid>> FindTicketingWorkAsync(DateTimeOffset now, DateTimeOffset startedBefore, DateTimeOffset deadlineBefore, int limit, CancellationToken cancellationToken)
        {
            WorkAskedWith = (now, startedBefore, deadlineBefore);
            return Task.FromResult<IReadOnlyList<Guid>>(TicketingWork);
        }

        public Task<Order?> FindOwnedAsync(Guid orderId, string customerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Order?> FindByIdempotencyKeyAsync(string customerId, string idempotencyKey, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Guid?> FindOrderIdBySelectedOfferAsync(Guid selectedOfferId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> TryAddAsync(Order order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> IsReleaseRequestPendingAsync(Guid paymentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> FindWithExpiredUnpaidItemsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> FindBookingsToReconcileAsync(DateTimeOffset startedBefore, DateTimeOffset now, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Order>> SearchAsync(string? bookingReference, Guid? orderId, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<Order>> FindWithItemStatusAsync(OrderItemStatus status, (DateTimeOffset CreatedAt, Guid Id)? after, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Order>> FindBookedAfterReleaseAsync((DateTimeOffset CreatedAt, Guid Id)? after, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Audit(AuditEntry entry)
        {
        }
    }
}
