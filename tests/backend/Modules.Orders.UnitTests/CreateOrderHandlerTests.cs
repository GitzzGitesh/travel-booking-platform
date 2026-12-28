using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.UnitTests;

public sealed class CreateOrderHandlerTests
{
    private static readonly Guid _selection = Guid.NewGuid();

    [Fact]
    public async Task A_confirmed_selection_becomes_an_order_awaiting_payment_at_the_flights_price()
    {
        var store = new FakeStore();

        var result = await Handler(store).HandleAsync(Command("key-1"), TestContext.Current.CancellationToken);

        result.Value.Created.ShouldBeTrue();
        var order = result.Value.Order;
        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
        order.IdempotencyKey.ShouldBe("key-1");
        order.Items.ShouldHaveSingleItem().AgreedPrice.ShouldBe(OrderTests.Price);
        order.Items[0].SelectedOfferId.ShouldBe(_selection);
        order.CreatedAt.ShouldBe(OrderTests.Now);
        store.Orders.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task The_order_keeps_the_selection_price_make_up_and_its_total_is_the_customer_total()
    {
        var store = new FakeStore();
        var p = OrderTests.MarkedUp;

        var order = (await Handler(store, new StubSelections(null) { Parts = p }).HandleAsync(Command("key-1"), TestContext.Current.CancellationToken)).Value.Order;

        order.Items[0].Price.ShouldBe(p);
        order.Total.ShouldBe(p.Total);
    }

    [Fact]
    public async Task A_selection_whose_total_is_not_its_parts_is_never_ordered()
    {
        var store = new FakeStore();
        var p = OrderTests.MarkedUp;
        var selections = new StubSelections(null) { Parts = p, Total = p.Total with { Amount = 271m } };

        await Should.ThrowAsync<InvalidOperationException>(() => Handler(store, selections).HandleAsync(Command("key-1"), TestContext.Current.CancellationToken));

        store.Orders.ShouldBeEmpty();
    }

    [Fact]
    public async Task Replaying_the_same_key_and_selection_returns_the_original_order()
    {
        var store = new FakeStore();
        var first = await Handler(store).HandleAsync(Command("key-1"), TestContext.Current.CancellationToken);

        var replay = await Handler(store).HandleAsync(Command("key-1"), TestContext.Current.CancellationToken);

        replay.Value.Created.ShouldBeFalse();
        replay.Value.Order.Id.ShouldBe(first.Value.Order.Id);
        store.Orders.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task The_same_key_for_another_selection_is_rejected()
    {
        var store = new FakeStore();
        await Handler(store).HandleAsync(Command("key-1"), TestContext.Current.CancellationToken);

        var reused = await Handler(store).HandleAsync(Command("key-1") with { SelectedOfferId = Guid.NewGuid() }, TestContext.Current.CancellationToken);

        reused.Error.ShouldBeOfType<CreateOrderFailure.IdempotencyKeyReused>();
    }

    [Fact]
    public async Task Another_key_for_an_already_ordered_selection_points_to_the_existing_order()
    {
        var store = new FakeStore();
        var first = await Handler(store).HandleAsync(Command("key-1"), TestContext.Current.CancellationToken);

        var second = await Handler(store).HandleAsync(Command("key-2"), TestContext.Current.CancellationToken);

        second.Error.ShouldBe(new CreateOrderFailure.SelectionAlreadyOrdered(first.Value.Order.Id));
        store.Orders.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Another_customers_order_for_the_selection_is_never_revealed()
    {
        var store = new FakeStore();
        await Handler(store).HandleAsync(Command("key-1"), TestContext.Current.CancellationToken);

        var someoneElse = await Handler(store).HandleAsync(Command("key-1", customer: "cust-2"), TestContext.Current.CancellationToken);

        // The selection is cust-1's: for anyone else it is simply not found, whether ordered or not.
        someoneElse.Error.ShouldBe(new CreateOrderFailure.SelectionUnavailable(ItemUnavailable.NotFound));
    }

    [Fact]
    public async Task The_same_key_from_another_customer_is_independent_of_the_first()
    {
        var store = new FakeStore();
        await Handler(store).HandleAsync(Command("key-1"), TestContext.Current.CancellationToken);

        var other = await Handler(store, new StubSelections(null, owner: "cust-2")).HandleAsync(Command("key-1", customer: "cust-2") with { SelectedOfferId = Guid.NewGuid() }, TestContext.Current.CancellationToken);

        other.Value.Created.ShouldBeTrue();
        other.Value.Order.CustomerId.ShouldBe("cust-2");
        other.Value.Order.Timeline[0].Actor.ShouldBe("customer:cust-2");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task An_order_needs_a_signed_in_customer(string customer)
    {
        var result = await Handler(new FakeStore()).HandleAsync(Command("key-1", customer), TestContext.Current.CancellationToken);

        result.Error.ShouldBeOfType<CreateOrderFailure.CustomerRequired>();
    }

    [Theory]
    [InlineData(FlightSelectionUnavailable.NotFound)]
    [InlineData(FlightSelectionUnavailable.NeedsPriceCheck)]
    [InlineData(FlightSelectionUnavailable.Expired)]
    [InlineData(FlightSelectionUnavailable.SoldOut)]
    public async Task A_selection_that_cannot_be_ordered_creates_nothing(FlightSelectionUnavailable reason)
    {
        var store = new FakeStore();

        var result = await Handler(store, new StubSelections(reason)).HandleAsync(Command("key-1"), TestContext.Current.CancellationToken);

        result.Error.ShouldBe(new CreateOrderFailure.SelectionUnavailable(Enum.Parse<ItemUnavailable>(reason.ToString())));
        store.Orders.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("ümlaut")]
    public async Task Invalid_idempotency_keys_are_rejected(string key)
    {
        var result = await Handler(new FakeStore()).HandleAsync(Command(key), TestContext.Current.CancellationToken);

        result.Error.ShouldBeOfType<CreateOrderFailure.InvalidIdempotencyKey>();
    }

    [Fact]
    public async Task Losing_an_insert_race_to_the_same_key_answers_as_a_replay()
    {
        var store = new FakeStore();
        var winner = OrderTests.NewOrder(_selection);
        store.LoseNextInsertTo(winner);

        var result = await Handler(store).HandleAsync(Command("key-1"), TestContext.Current.CancellationToken);

        result.Value.Created.ShouldBeFalse();
        result.Value.Order.ShouldBeSameAs(winner);
    }

    private static CreateOrder Command(string key, string customer = "cust-1") => new(customer, key, _selection, "trace-0");

    private static CreateOrderHandler Handler(FakeStore store, IFlightSelections? selections = null) =>
        new(new OrderItemSelections(selections ?? new StubSelections(null), new StubHotelSelections()), store, new FakeTimeProvider(OrderTests.Now));

    // The selection belongs to cust-1, as Flights enforces: anyone else gets NotFound.
    private sealed class StubSelections(FlightSelectionUnavailable? unavailable, string owner = "cust-1") : IFlightSelections
    {
        /// <summary>The selection's price make-up (ADR 0038); none: no charges.</summary>
        public ItemPrice? Parts { get; init; }

        /// <summary>The selection's stated total; by default its parts'.</summary>
        public Money? Total { get; init; }

        public Task<Result<BookableFlightSelection, FlightSelectionUnavailable>> GetBookableAsync(Guid selectedOfferId, string customerId, CancellationToken cancellationToken) =>
            Task.FromResult(customerId != owner ? Result<BookableFlightSelection, FlightSelectionUnavailable>.Failure(FlightSelectionUnavailable.NotFound)
                : unavailable is { } reason
                ? Result<BookableFlightSelection, FlightSelectionUnavailable>.Failure(reason)
                : Result<BookableFlightSelection, FlightSelectionUnavailable>.Success(Selection(selectedOfferId)));

        private BookableFlightSelection Selection(Guid selectedOfferId)
        {
            var total = Total ?? Parts?.Total ?? OrderTests.Price;
            var selection = new BookableFlightSelection(selectedOfferId, total, OrderTests.Now.AddMinutes(30), null, null) { SupplierPrice = total, Markup = new(0m, total.Currency), ServiceFee = new(0m, total.Currency) };
            return Parts is not { } p ? selection : selection with
            {
                SupplierPrice = p.Supplier,
                Markup = p.Markup,
                ServiceFee = p.ServiceFee,
                PricingRuleId = p.RuleId,
                PricingRuleVersion = p.RuleVersion,
            };
        }

        public Task<Result<BookableFlightSelection, FlightSelectionUnavailable>> RevalidateAsync(Guid selectedOfferId, string customerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Order creation never calls the supplier.");
    }

    private sealed class FakeStore : IOrderStore
    {
        private Order? _raceWinner;

        public List<Order> Orders { get; } = [];

        public void LoseNextInsertTo(Order winner) => _raceWinner = winner;

        public Task<Order?> FindAsync(Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult(Orders.SingleOrDefault(o => o.Id == orderId));

        public Task<Order?> FindOwnedAsync(Guid orderId, string customerId, CancellationToken cancellationToken) =>
            Task.FromResult(Orders.SingleOrDefault(o => o.Id == orderId && o.CustomerId == customerId));

        public Task<Order?> FindByIdempotencyKeyAsync(string customerId, string idempotencyKey, CancellationToken cancellationToken) =>
            Task.FromResult(Orders.SingleOrDefault(o => o.CustomerId == customerId && o.IdempotencyKey == idempotencyKey));

        public Task<Guid?> FindOrderIdBySelectedOfferAsync(Guid selectedOfferId, CancellationToken cancellationToken) =>
            Task.FromResult(Orders.Where(o => o.Items.Any(i => i.SelectedOfferId == selectedOfferId)).Select(o => (Guid?)o.Id).SingleOrDefault());

        public Task<bool> TryAddAsync(Order order, CancellationToken cancellationToken)
        {
            if (_raceWinner is { } winner)
            {
                Orders.Add(winner);
                _raceWinner = null;
                return Task.FromResult(false);
            }

            Orders.Add(order);
            return Task.FromResult(true);
        }

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public void Publish<TEvent>(TEvent integrationEvent, string? correlationId)
            where TEvent : IIntegrationEvent => throw new NotSupportedException("Order creation publishes nothing.");

        public Task<IReadOnlyList<Guid>> FindTicketingWorkAsync(DateTimeOffset now, DateTimeOffset startedBefore, DateTimeOffset deadlineBefore, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> FindBookingsToReconcileAsync(DateTimeOffset startedBefore, DateTimeOffset now, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Order>> SearchAsync(string? bookingReference, Guid? orderId, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Order>> FindWithItemStatusAsync(OrderItemStatus status, (DateTimeOffset CreatedAt, Guid Id)? after, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Order>> FindBookedAfterReleaseAsync((DateTimeOffset CreatedAt, Guid Id)? after, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Audit(TravelBooking.BuildingBlocks.Audit.AuditEntry entry)
        {
        }

        public Task<IReadOnlyList<Guid>> FindWithExpiredUnpaidItemsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> IsReleaseRequestPendingAsync(Guid paymentId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
