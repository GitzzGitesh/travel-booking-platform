using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.Modules.Flights.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Payments.Contracts;

namespace TravelBooking.Modules.Orders.UnitTests;

/// <summary>
/// Staff flight cancellation through the refund flow (ADR 0037; F-40, F-41, F-42, F-46 to F-49): what may be refunded is
/// settled before anything is sent; the item and its case are saved first and only that request sends; the refund comes
/// from what the supplier states, never typed and never shrunk; an unknown answer is looked up by our reference and sent
/// again only while the booking is still active; a booking never charged is cancelled with its hold released.
/// </summary>
public sealed class FlightCancellationsTests
{
    private static readonly Guid _paymentId = Guid.NewGuid();
    private static readonly CurrencyCode _xts = OrderTests.Price.Currency;
    private readonly FakeTimeProvider _clock = new(OrderTests.Now.AddMinutes(1));
    private readonly StubBookings _flights = new();
    private readonly FakeStore _store = new();
    private readonly FakeRefundCaseStore _cases = new();
    private readonly FakeCancellationRequestStore _requests = new();
    private readonly FakePayments _payments = new();
    private readonly Order _order = OrderTests.NewOrder();

    public FlightCancellationsTests()
    {
        _order.StartBooking(_paymentId.ToString(), Context());
        _order.Confirm(ItemId, "mock", "ABC234", Context(), TicketingStatus.Pending, _clock.GetUtcNow().AddHours(24)).IsSuccess.ShouldBeTrue();
        _store.Orders.Add(_order);
    }

    private Guid ItemId => _order.Items[0].Id;

    private OrderItem Item => _order.Items[0];

    [Fact]
    public async Task F40_a_same_day_void_refunds_what_was_paid_once_approved()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Cancelled, "TicketsVoided", OrderTests.Price);

        var (outcome, refundCase) = await Open();

        outcome.ShouldBe(RefundCaseOutcome.Done);
        (Item.Status, refundCase!.Status, refundCase.AmountValue).ShouldBe((OrderItemStatus.Cancelled, RefundCaseStatus.PendingApproval, 270m));
        _flights.Cancelled.ShouldBe([ItemId.ToString()]);
        _store.Published.OfType<OrderCancellationRecorded>().ShouldHaveSingleItem().RefundCaseId.ShouldBe(refundCase.Id);
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldBeEmpty();
    }

    [Fact]
    public async Task F41_a_later_refund_is_what_the_supplier_states_less_our_fee()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Cancelled, "TicketsRefunded", new Money(216m, _xts));

        var (_, refundCase) = await Open(fee: 10m);

        (refundCase!.Status, refundCase.AmountValue, refundCase.SupplierRefundValue, refundCase.FeeValue).ShouldBe((RefundCaseStatus.PendingApproval, 206m, 216m, 10m));
    }

    [Fact]
    public async Task The_supplier_never_refunds_more_than_was_paid()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Cancelled, "TicketsVoided", new Money(999m, _xts));

        var (_, refundCase) = await Open();

        refundCase!.AmountValue.ShouldBe(270m);
    }

    [Fact]
    public async Task A_typed_supplier_refund_is_refused_for_a_flight_and_nothing_is_sent()
    {
        Charged();

        var (outcome, _) = await Handler().OpenAsync(Command(supplierReference: "DESK-1", supplierRefund: 270m), CancellationToken.None);

        outcome.ShouldBe(RefundCaseOutcome.SupplierRefundNotAccepted);
        _flights.Cancelled.ShouldBeEmpty();
    }

    [Fact]
    public async Task Money_held_by_other_refunds_refuses_the_cancellation_before_anything_is_sent()
    {
        Charged(refunded: 100m);

        var (outcome, _) = await Open();

        outcome.ShouldBe(RefundCaseOutcome.ExceedsRefundable);
        (Item.Status, _flights.Cancelled.Count, _cases.Cases.Count).ShouldBe((OrderItemStatus.Fulfilled, 0, 0));
    }

    [Fact]
    public async Task A_charge_still_being_made_is_refused_and_a_failed_one_cancels_with_nothing_to_refund()
    {
        Ticket();
        _order.SettlePayment(Context()).ShouldNotBeNull(); // the charge was asked for
        _payments.Live = new LiveOrderPayment(_paymentId, OrderPaymentStatus.Authorized, false);

        (await Open()).Outcome.ShouldBe(RefundCaseOutcome.CaptureInProgress);
        _flights.Cancelled.ShouldBeEmpty();

        _payments.Live = null; // the charge failed: nothing held, nothing charged
        var (outcome, refundCase) = await Open(key: "key-2");

        outcome.ShouldBe(RefundCaseOutcome.Done);
        (Item.Status, refundCase!.Status).ShouldBe((OrderItemStatus.Cancelled, RefundCaseStatus.NoRefund));
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldBeEmpty(); // its settlement was already asked for
    }

    [Fact]
    public async Task F48_a_flight_never_charged_is_cancelled_with_its_hold_released_and_no_not_booked_notice()
    {
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Cancelled, "BookingCancelled", null);

        var (outcome, refundCase) = await Open();

        outcome.ShouldBe(RefundCaseOutcome.Done);
        (Item.Status, refundCase!.Status, refundCase.AmountValue).ShouldBe((OrderItemStatus.Cancelled, RefundCaseStatus.NoRefund, 0m));
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldHaveSingleItem().PaymentId.ShouldBe(_paymentId);
        _store.Published.OfType<OrderBookingSettled>().ShouldBeEmpty();
        _store.Published.OfType<OrderCancellationRecorded>().ShouldHaveSingleItem();
        _flights.Ticketed.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_item_and_its_case_are_saved_before_the_call_so_a_request_that_lost_sends_nothing()
    {
        Charged();
        _store.FailNextSaves = 1;

        var (outcome, _) = await Open();

        outcome.ShouldNotBe(RefundCaseOutcome.Done); // the fake keeps what the real store forgets, so it reads as a replay
        _flights.Cancelled.ShouldBeEmpty();
    }

    [Fact]
    public async Task F42_an_unknown_answer_is_looked_up_never_sent_again_and_settled_by_the_lookup()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Unknown);

        var (outcome, refundCase) = await Open();

        outcome.ShouldBe(RefundCaseOutcome.AwaitingSupplier);
        (Item.Status, refundCase!.Status).ShouldBe((OrderItemStatus.CancellationPending, RefundCaseStatus.AwaitingSupplier));

        await Resolve(); // before its lookup time: nothing
        _flights.LookedUp.ShouldBeEmpty();

        _clock.Advance(TimeSpan.FromMinutes(5));
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Cancelled, "mock", "ABC234", CancellationKind: "TicketsVoided", SupplierRefund: OrderTests.Price);
        await Resolve();

        _flights.Cancelled.Count.ShouldBe(1); // never sent again
        (Item.Status, refundCase.Status, refundCase.AmountValue).ShouldBe((OrderItemStatus.Cancelled, RefundCaseStatus.PendingApproval, 270m));
    }

    [Fact]
    public async Task An_exception_from_the_call_is_an_unknown_answer()
    {
        Charged();
        _flights.CancellationThrows = true;

        (await Open()).Outcome.ShouldBe(RefundCaseOutcome.AwaitingSupplier);

        Item.Status.ShouldBe(OrderItemStatus.CancellationPending);
    }

    [Fact]
    public async Task A_booking_still_active_after_a_lost_answer_is_sent_again_once_saved_first()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Unknown);
        await Open();
        _clock.Advance(TimeSpan.FromMinutes(5));
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Booked, "mock", "ABC234", FlightTicketingStatus.Issued, TicketNumbers: ["9990000000001"]);

        _store.FailNextSaves = 1; // the attempt loses: nothing is sent
        await Resolve();
        _flights.Cancelled.Count.ShouldBe(1);

        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Cancelled, "TicketsVoided", OrderTests.Price);
        _clock.Advance(TimeSpan.FromMinutes(5)); // the fake keeps the lost attempt's lookup time, as a stored attempt would
        await Resolve();

        _flights.Cancelled.Count.ShouldBe(2);
        Item.Status.ShouldBe(OrderItemStatus.Cancelled);
    }

    [Fact]
    public async Task A_never_ticketed_booking_gone_after_the_window_is_cancelled_and_released()
    {
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Unknown);
        await Open();
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.NotFound, "mock");

        _clock.Advance(TimeSpan.FromMinutes(5));
        await Resolve(); // gone, but not yet conclusive
        Item.Status.ShouldBe(OrderItemStatus.CancellationPending);

        _clock.Advance(TimeSpan.FromMinutes(15));
        await Resolve();

        Item.Status.ShouldBe(OrderItemStatus.Cancelled);
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task F49_still_unresolved_after_its_limit_alerts_once_and_keeps_looking_without_refunding()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Unknown);
        var (_, refundCase) = await Open();

        _clock.Advance(TimeSpan.FromHours(25));
        await Resolve();
        _clock.Advance(TimeSpan.FromHours(1));
        await Resolve();

        _order.Timeline.Count(e => e.Reason.StartsWith("Alert: the cancellation is still unresolved", StringComparison.Ordinal)).ShouldBe(1);
        (Item.Status, refundCase!.Status).ShouldBe((OrderItemStatus.CancellationPending, RefundCaseStatus.AwaitingSupplier));
        Item.NextTicketingLookupAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task F49_a_booking_that_stays_active_is_sent_again_with_backoff_and_alerted_once_after_its_limit()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Unknown);
        var (_, refundCase) = await Open();
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Booked, "mock", "ABC234", FlightTicketingStatus.Issued, TicketNumbers: ["9990000000001"]);

        for (var minute = 0; minute < 25 * 60; minute += 5)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            await Resolve();
        }

        _flights.Cancelled.Count.ShouldBeLessThan(60); // every 5 min would be 301 sends; the backoff reaches 30 min
        _order.Timeline.Count(e => e.Reason.StartsWith("Alert: the cancellation is still unresolved", StringComparison.Ordinal)).ShouldBe(1);
        _order.Timeline.ShouldNotContain(e => e.Reason.Contains("tickets issued after the cancellation", StringComparison.Ordinal)); // it was ticketed before
        (Item.Status, refundCase!.Status).ShouldBe((OrderItemStatus.CancellationPending, RefundCaseStatus.AwaitingSupplier));
    }

    [Fact]
    public async Task F49_tickets_that_turn_up_then_a_refusal_never_let_the_booking_lapse_or_release_the_hold()
    {
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Unknown);
        var (_, refundCase) = await Open();
        _clock.Advance(TimeSpan.FromMinutes(5));
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Booked, "mock", "ABC234", FlightTicketingStatus.Issued, TicketNumbers: ["9990000000001"]);
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.NotCancelled, Detail: "The supplier did not cancel the booking");

        await Resolve();
        _clock.Advance(TimeSpan.FromHours(1));
        await Resolve();

        (Item.Status, refundCase!.Status).ShouldBe((OrderItemStatus.CancellationPending, RefundCaseStatus.AwaitingSupplier));
        Item.CancellationEscalatedAt.ShouldNotBeNull();
        Item.NextTicketingLookupAt.ShouldNotBeNull(); // still looked up
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldBeEmpty();
        _store.Published.OfType<OrderCancellationRecorded>().ShouldBeEmpty();
        _order.Timeline.Count(e => e.Reason.StartsWith("Alert: the supplier shows tickets issued after", StringComparison.Ordinal)).ShouldBe(1); // once
    }

    [Fact]
    public async Task A_late_answer_uses_the_fee_stored_when_the_case_was_opened()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Unknown);
        var (_, refundCase) = await Open(fee: 10m);
        _clock.Advance(TimeSpan.FromMinutes(5));
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Cancelled, "mock", "ABC234", CancellationKind: "TicketsVoided", SupplierRefund: OrderTests.Price);

        await Resolve(); // the Worker has no fee of its own: the case's

        (refundCase!.Status, refundCase.AmountValue, refundCase.FeeValue).ShouldBe((RefundCaseStatus.PendingApproval, OrderTests.Price.Amount - 10m, 10m));
    }

    [Fact]
    public async Task Whoever_recorded_the_suppliers_refund_neither_approves_nor_withdraws_a_case_they_did_not_open()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Cancelled, "TicketsRefunded", null);
        var (_, refundCase) = await Open();
        var stater = new RefundActor("staff-3", "account-c");
        (await Handler().StateSupplierRefundAsync(refundCase!.Id, 216m, "STMT-1", "TICKET-2", "key-s", stater, Source(), CancellationToken.None)).Outcome
            .ShouldBe(RefundCaseOutcome.Done);

        var withdrawn = await Handler().DecideAsync(refundCase.Id, false, "TICKET-4", stater, isChecker: false, Source(), CancellationToken.None);
        var approved = await Handler().DecideAsync(refundCase.Id, true, "TICKET-4", stater, isChecker: true, Source(), CancellationToken.None);
        var byOpener = await Handler().DecideAsync(refundCase.Id, false, "TICKET-4", new RefundActor("staff-1", "account-a"), isChecker: false, Source(), CancellationToken.None);

        withdrawn.Outcome.ShouldBe(RefundCaseOutcome.NotRequester);
        approved.Outcome.ShouldNotBe(RefundCaseOutcome.Done);
        byOpener.Outcome.ShouldBe(RefundCaseOutcome.Done); // the opener may still withdraw it
    }

    [Fact]
    public async Task The_quote_refuses_what_opening_the_case_would_refuse_and_otherwise_states_the_suppliers_refund()
    {
        Ticket();
        _order.SettlePayment(Context()).ShouldNotBeNull();
        _payments.Live = new LiveOrderPayment(_paymentId, OrderPaymentStatus.Authorized, false);
        (await Quote()).Outcome.ShouldBe(RefundQuoteOutcome.CaptureInProgress); // as opening the case would be

        _payments.Live = null;
        _payments.Balance = new OrderPaymentBalance(_paymentId, OrderTests.Price, new Money(100m, _xts));
        (await Quote()).Outcome.ShouldBe(RefundQuoteOutcome.ExceedsRefundable); // other refunds hold part of it

        _payments.Balance = new OrderPaymentBalance(_paymentId, OrderTests.Price, new Money(0m, _xts));
        _flights.NextQuote = new FlightCancellationQuoteResult(FlightCancellationQuoteOutcome.Quoted, "TicketsRefunded", new Money(216m, _xts));
        var (outcome, quote) = await Quote();

        (outcome, quote!.Refund, quote.NeverCharged).ShouldBe((RefundQuoteOutcome.Quoted, (Money?)new Money(216m, _xts), false));
        (Item.Status, _flights.Cancelled.Count).ShouldBe((OrderItemStatus.Fulfilled, 0)); // a read
    }

    [Fact]
    public async Task A_never_charged_flight_is_quoted_as_nothing_to_refund_without_asking_the_supplier()
    {
        var (outcome, quote) = await Quote();

        (outcome, quote!.NeverCharged, quote.Refund!.Value.Amount).ShouldBe((RefundQuoteOutcome.Quoted, true, 0m));
        _flights.Quoted.ShouldBeEmpty();
    }

    [Fact]
    public async Task F46_a_refused_ticketed_flight_stands_and_its_case_closes()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.NotCancelled, Detail: "The supplier did not cancel the booking");

        var (outcome, refundCase) = await Open();

        outcome.ShouldBe(RefundCaseOutcome.Done);
        (Item.Status, refundCase!.Status, refundCase.HoldsRefundable(_clock.GetUtcNow())).ShouldBe((OrderItemStatus.Fulfilled, RefundCaseStatus.Rejected, false));
        _store.Published.OfType<OrderCancellationRecorded>().ShouldBeEmpty();

        // Staff may now record the cancellation the supplier's desk made, as for a hotel.
        var (desk, deskCase) = await Handler().OpenAsync(Command(key: "key-desk", supplierReference: "DESK-1", supplierRefund: 200m), CancellationToken.None);
        desk.ShouldBe(RefundCaseOutcome.Done);
        (Item.Status, deskCase!.AmountValue).ShouldBe((OrderItemStatus.Cancelled, 200m));
    }

    [Fact]
    public async Task F46_a_refused_flight_never_ticketed_is_cancelled_with_nothing_to_refund()
    {
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.NotCancelled);

        var (_, refundCase) = await Open();

        (Item.Status, refundCase!.Status).ShouldBe((OrderItemStatus.Cancelled, RefundCaseStatus.NoRefund));
        _store.Published.OfType<OrderPaymentReleaseRequested>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task F47_an_unstated_refund_waits_for_a_statement_whose_recorder_cannot_approve_it()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Cancelled, "TicketsRefunded", null);

        var (outcome, refundCase) = await Open();

        outcome.ShouldBe(RefundCaseOutcome.AwaitingSupplier);
        (Item.Status, refundCase!.Status).ShouldBe((OrderItemStatus.Cancelled, RefundCaseStatus.AwaitingSupplier));
        _store.Published.OfType<OrderCancellationRecorded>().ShouldHaveSingleItem(); // the customer is told now
        _order.Timeline[^1].Reason.ShouldContain("record it from the supplier's statement");

        var stater = new RefundActor("staff-3", "account-c");
        var (stated, after) = await Handler().StateSupplierRefundAsync(refundCase.Id, 216m, "STMT-1", "TICKET-2", "key-s", stater, Source(), CancellationToken.None);
        stated.ShouldBe(RefundCaseOutcome.Done);
        (after!.Status, after.AmountValue).ShouldBe((RefundCaseStatus.PendingApproval, 216m));

        (await Handler().StateSupplierRefundAsync(refundCase.Id, 216m, "STMT-1", "TICKET-2", "key-s", stater, Source(), CancellationToken.None)).Outcome
            .ShouldBe(RefundCaseOutcome.Replayed);
        (await Handler().StateSupplierRefundAsync(refundCase.Id, 100m, "STMT-1", "TICKET-2", "key-s", stater, Source(), CancellationToken.None)).Outcome
            .ShouldBe(RefundCaseOutcome.IdempotencyConflict);
        (await Handler().StateSupplierRefundAsync(refundCase.Id, 100m, "STMT-1", "TICKET-2", "key-t", new RefundActor("staff-4", "account-d"), Source(),
            CancellationToken.None)).Outcome.ShouldBe(RefundCaseOutcome.NotAwaitingStatement);
        after.Approve("staff-3", "account-c", "TICKET-3", _clock.GetUtcNow()).ShouldBe(RefundCaseRefusal.SelfApproval);
    }

    [Fact]
    public async Task A_refund_stated_in_another_currency_waits_for_a_statement()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Cancelled, "TicketsVoided", new Money(270m, new CurrencyCode("EUR")));

        var (_, refundCase) = await Open();

        refundCase!.Status.ShouldBe(RefundCaseStatus.AwaitingSupplier);
    }

    [Fact]
    public async Task A_customers_open_request_is_completed_when_the_supplier_cancels()
    {
        Charged();
        var request = CancellationRequest.Open(_order.Id, "cust-1", "req-1", _clock.GetUtcNow());
        _requests.Add(request);
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Unknown);
        await Open();
        request.Status.ShouldBe(CancellationRequestStatus.Open); // the booking still stands

        _clock.Advance(TimeSpan.FromMinutes(5));
        _flights.NextLookup = new FlightBookingResult(FlightBookingStatus.Cancelled, "mock", "ABC234", CancellationKind: "TicketsVoided", SupplierRefund: OrderTests.Price);
        await Resolve();

        request.Status.ShouldBe(CancellationRequestStatus.Completed);
    }

    [Fact]
    public async Task A_replay_returns_the_same_case_and_sends_nothing_more()
    {
        Charged();
        _flights.NextCancellation = new FlightCancellationResult(FlightCancellationOutcome.Unknown);
        var (_, first) = await Open();

        var (outcome, again) = await Open();

        (outcome, again!.Id).ShouldBe((RefundCaseOutcome.Replayed, first!.Id));
        _flights.Cancelled.Count.ShouldBe(1);
    }

    // Ticketed and charged: Payments holds the capture (less any refund already made).
    private void Charged(decimal refunded = 0m)
    {
        Ticket();
        _order.SettlePayment(Context()).ShouldNotBeNull();
        _payments.Balance = new OrderPaymentBalance(_paymentId, OrderTests.Price, new Money(refunded, _xts));
    }

    private void Ticket()
    {
        _order.StartTicketing(ItemId, Context());
        _order.Fulfil(ItemId, ["9990000000001"], Context()).IsSuccess.ShouldBeTrue();
    }

    private Task<(RefundCaseOutcome Outcome, RefundCase? Case)> Open(decimal fee = 0m, string key = "key-1") =>
        Handler(fee).OpenAsync(Command(key: key), CancellationToken.None);

    private OpenRefundCase Command(string key = "key-1", string? supplierReference = null, decimal? supplierRefund = null) =>
        new(_order.Id, RefundCaseKind.Cancellation, [ItemId], supplierReference, supplierRefund, null, "TICKET-1", key, new RefundActor("staff-1", "account-a"), Source());

    private Task<(RefundQuoteOutcome Outcome, RefundQuote? Quote)> Quote() =>
        new RefundQuoteQuery(_store, _cases, _payments, _flights, Options.Create(new RefundOptions()), _clock).QuoteAsync(_order.Id, ItemId, CancellationToken.None);

    private Task Resolve() =>
        Cancellations().ResolveAsync(_order.Id, ItemId, new TransitionContext(_clock.GetUtcNow(), FlightTicketing.Actor, "trace-w"), CancellationToken.None);

    private RefundCaseHandler Handler(decimal fee = 0m)
    {
        var refunds = new RefundOptions();
        refunds.CancellationFee[_xts.Value] = fee;
        return new RefundCaseHandler(_store, _cases, _requests, _payments, Options.Create(refunds), Options.Create(new TicketingOptions()), Cancellations(), _clock,
            NullLogger<RefundCaseHandler>.Instance);
    }

    private FlightCancellations Cancellations() =>
        new(_store, _cases, _requests, _flights, Options.Create(new TicketingOptions()), NullLogger<FlightCancellations>.Instance);

    private static AuditSource Source() => new("trace-r", null, null);

    private TransitionContext Context() => new(_clock.GetUtcNow(), "system", "trace-t");

    private sealed class FakePayments : IOrderPayments
    {
        public OrderPaymentBalance? Balance { get; set; }

        public LiveOrderPayment? Live { get; set; }

        public Task<OrderPaymentBalance?> FindRefundableAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Balance);

        public Task<LiveOrderPayment?> FindLiveAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Live);

        public Task<Result<OrderPaymentResult, OrderPaymentFailure>> AuthorizeAsync(OrderPaymentRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<OrderPaymentResult?> ResumeAsync(Guid orderId, string customerId, string idempotencyKey, string? correlationId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeStore : IOrderStore
    {
        private readonly List<IIntegrationEvent> _pending = [];

        public List<Order> Orders { get; } = [];

        public List<IIntegrationEvent> Published { get; } = [];

        public int FailNextSaves { get; set; }

        public Task<Order?> FindAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Orders.SingleOrDefault(o => o.Id == orderId));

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

        public Task<IReadOnlyList<Guid>> FindTicketingWorkAsync(DateTimeOffset now, DateTimeOffset startedBefore, DateTimeOffset deadlineBefore, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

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

        public void Audit(AuditEntry entry)
        {
        }
    }
}
