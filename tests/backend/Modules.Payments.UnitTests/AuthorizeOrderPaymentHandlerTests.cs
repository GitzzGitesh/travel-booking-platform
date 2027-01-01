using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Modules.Payments.Application;
using TravelBooking.Modules.Payments.Contracts;
using TravelBooking.Modules.Payments.Domain;
using TravelBooking.Modules.Payments.Ports;

namespace TravelBooking.Modules.Payments.UnitTests;

/// <summary>
/// Authorizing an order's total as a persisted attempt (payment-lifecycle.md; F-20, F-21, F-32): saved before the
/// provider call, one authorization per attempt, unknown outcomes looked up by our reference, never re-authorized.
/// </summary>
public sealed class AuthorizeOrderPaymentHandlerTests
{
    private static readonly DateTimeOffset _now = new(2027, 1, 15, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _window = TimeSpan.FromMinutes(15);
    private static readonly Money _total = new(270m, new CurrencyCode("XTS"));
    private static readonly Guid _orderId = Guid.NewGuid();

    private readonly FakeTimeProvider _clock = new(_now);
    private readonly FakeStore _store = new();
    private readonly ScriptedProvider _provider = new();

    [Fact]
    public async Task The_attempt_is_saved_before_the_provider_is_called_and_records_the_authorization()
    {
        _provider.OnAuthorize = details =>
        {
            _store.Attempts.ShouldHaveSingleItem().Status.ShouldBe(PaymentAttemptStatus.Authorizing);
            return Snapshot(details.Reference, PaymentState.Authorized);
        };

        var result = (await Handler().AuthorizeAsync(Request("key-1"), Ct)).Value;

        result.Status.ShouldBe(OrderPaymentStatus.Authorized);
        var attempt = _store.Attempts.ShouldHaveSingleItem();
        result.PaymentId.ShouldBe(attempt.Id);
        (attempt.Status, attempt.ProviderId, attempt.ProviderPaymentId).ShouldBe((PaymentAttemptStatus.Authorized, "stub", $"pi_{attempt.Reference}"));
        attempt.Events.Select(e => e.ToStatus).ShouldBe(["Authorizing", "Authorized"]);
        _provider.Authorizations.ShouldBe(1);
    }

    [Fact]
    public async Task F20_a_decline_is_final_and_replaying_the_key_returns_it_without_a_second_authorization()
    {
        _provider.OnAuthorize = details => Ok(Snapshot(details.Reference, PaymentState.Declined).Value with { DeclineReason = PaymentDeclineReason.InsufficientFunds });
        var handler = Handler();

        var first = (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value;
        var replay = (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value;

        // Generic decline: the reason stays on the attempt (operations data), never in the result other modules pass on.
        first.ShouldBe(new OrderPaymentResult(first.PaymentId, OrderPaymentStatus.Declined, _total));
        _store.Attempts.Single(a => a.Id == first.PaymentId).DeclineReason.ShouldBe("InsufficientFunds");
        replay.ShouldBe(first);
        (_provider.Authorizations, _provider.Lookups).ShouldBe((1, 0));
    }

    [Fact]
    public async Task F32_another_key_is_refused_while_an_attempt_may_hold_funds()
    {
        _provider.OnAuthorize = _ => Result<PaymentSnapshot, ProviderError>.Failure(new ProviderError(ProviderErrorKind.Unknown, "stub"));
        var handler = Handler();
        await handler.AuthorizeAsync(Request("key-1"), Ct);

        var other = await handler.AuthorizeAsync(Request("key-2"), Ct);

        other.Error.ShouldBe(OrderPaymentFailure.PaymentInProgress);
        (_provider.Authorizations, _store.Attempts.Count).ShouldBe((1, 1));
    }

    [Fact]
    public async Task A_new_key_is_a_new_attempt()
    {
        _provider.OnAuthorize = details => Snapshot(details.Reference, PaymentState.Declined);
        var handler = Handler();

        var first = (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value;
        _provider.OnAuthorize = details => Snapshot(details.Reference, PaymentState.Authorized);
        var second = (await handler.AuthorizeAsync(Request("key-2"), Ct)).Value;

        second.PaymentId.ShouldNotBe(first.PaymentId);
        second.Status.ShouldBe(OrderPaymentStatus.Authorized);
        _store.Attempts.Count.ShouldBe(2);
    }

    [Fact]
    public async Task An_unknown_authorization_is_pending_and_the_replay_looks_it_up_instead_of_authorizing_again()
    {
        _provider.OnAuthorize = _ => Result<PaymentSnapshot, ProviderError>.Failure(new ProviderError(ProviderErrorKind.Unavailable, "stub"));
        _provider.OnLookup = reference => new PaymentLookup(Snapshot(reference, PaymentState.Authorized).Value);
        var handler = Handler();

        var first = (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value;
        var replay = (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value;

        first.Status.ShouldBe(OrderPaymentStatus.Pending);
        replay.ShouldBe(first with { Status = OrderPaymentStatus.Authorized });
        (_provider.Authorizations, _provider.Lookups).ShouldBe((1, 1));
        _store.Attempts.Single().Events.Select(e => e.ToStatus).ShouldBe(["Authorizing", "AuthorizationUnknown", "Authorized"]);
    }

    [Fact]
    public async Task An_attempt_left_Authorizing_by_a_crash_is_looked_up_not_authorized_again()
    {
        var crashed = PaymentAttempt.Start(_orderId, "cust-1", "key-1", _total, new PaymentChange(_now, "customer", null));
        _store.Attempts.Add(crashed);
        _provider.OnLookup = reference => new PaymentLookup(Snapshot(reference, PaymentState.Authorized).Value);

        var result = (await Handler().AuthorizeAsync(Request("key-1"), Ct)).Value;

        result.ShouldBe(new OrderPaymentResult(crashed.Id, OrderPaymentStatus.Authorized, _total));
        (_provider.Authorizations, _provider.Lookups).ShouldBe((0, 1));
    }

    [Fact]
    public async Task Not_found_stays_pending_inside_the_consistency_window_and_fails_after_it()
    {
        _provider.OnAuthorize = _ => Result<PaymentSnapshot, ProviderError>.Failure(new ProviderError(ProviderErrorKind.Unknown, "stub"));
        _provider.OnLookup = _ => new PaymentLookup(null);
        var handler = Handler();
        await handler.AuthorizeAsync(Request("key-1"), Ct);

        _clock.Advance(_window - TimeSpan.FromSeconds(1));
        var early = (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value;
        _clock.Advance(TimeSpan.FromSeconds(1));
        var late = (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value;

        early.Status.ShouldBe(OrderPaymentStatus.Pending);
        late.Status.ShouldBe(OrderPaymentStatus.Failed);
        _provider.Authorizations.ShouldBe(1);
    }

    [Fact]
    public async Task A_rejected_first_call_held_nothing_but_a_rejected_lookup_proves_nothing()
    {
        _provider.OnAuthorize = _ => Result<PaymentSnapshot, ProviderError>.Failure(new ProviderError(ProviderErrorKind.InvalidRequest, "stub"));
        var rejected = (await Handler().AuthorizeAsync(Request("key-1"), Ct)).Value;

        _provider.OnAuthorize = _ => Result<PaymentSnapshot, ProviderError>.Failure(new ProviderError(ProviderErrorKind.Unavailable, "stub"));
        _provider.OnLookupError = new ProviderError(ProviderErrorKind.InvalidRequest, "stub");
        await Handler().AuthorizeAsync(Request("key-2"), Ct);
        var lookedUp = (await Handler().AuthorizeAsync(Request("key-2"), Ct)).Value;

        rejected.Status.ShouldBe(OrderPaymentStatus.Failed);
        lookedUp.Status.ShouldBe(OrderPaymentStatus.Pending);
    }

    [Fact]
    public async Task F21_a_challenge_hands_the_customer_action_to_the_caller_and_the_replay_looks_it_up()
    {
        _provider.OnAuthorize = details => Ok(Snapshot(details.Reference, PaymentState.RequiresAction).Value with { CustomerActionToken = new CustomerActionToken("secret_1") });
        _provider.OnLookup = reference => new PaymentLookup(Snapshot(reference, PaymentState.Authorized).Value);
        var handler = Handler();

        var challenge = (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value;
        var completed = (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value;

        (challenge.Status, challenge.CustomerAction).ShouldBe((OrderPaymentStatus.ActionRequired, "secret_1"));
        (completed.Status, completed.CustomerAction).ShouldBe((OrderPaymentStatus.Authorized, null));
        _provider.Authorizations.ShouldBe(1);
    }

    [Fact]
    public async Task A_lookup_reporting_another_amount_goes_to_manual_review()
    {
        _provider.OnAuthorize = _ => Result<PaymentSnapshot, ProviderError>.Failure(new ProviderError(ProviderErrorKind.Unknown, "stub"));
        _provider.OnLookup = reference => new PaymentLookup(Snapshot(reference, PaymentState.Authorized).Value with { Amount = _total with { Amount = 1m } });
        var handler = Handler();
        await handler.AuthorizeAsync(Request("key-1"), Ct);

        var result = (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value;

        result.Status.ShouldBe(OrderPaymentStatus.ManualReview);
    }

    [Theory]
    [InlineData(PaymentState.Captured)] // never captured by us: unexpected in the authorization phase
    [InlineData(PaymentState.Voided)]
    public async Task A_lookup_reporting_a_later_phase_goes_to_manual_review(PaymentState state)
    {
        _provider.OnAuthorize = _ => Result<PaymentSnapshot, ProviderError>.Failure(new ProviderError(ProviderErrorKind.Unknown, "stub"));
        _provider.OnLookup = reference => new PaymentLookup(Snapshot(reference, state).Value);
        var handler = Handler();
        await handler.AuthorizeAsync(Request("key-1"), Ct);

        (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value.Status.ShouldBe(OrderPaymentStatus.ManualReview);
    }

    [Fact]
    public async Task Reusing_a_key_for_another_amount_or_customer_is_refused()
    {
        _provider.OnAuthorize = details => Snapshot(details.Reference, PaymentState.Authorized);
        var handler = Handler();
        await handler.AuthorizeAsync(Request("key-1"), Ct);

        (await handler.AuthorizeAsync(Request("key-1") with { Amount = _total with { Amount = 271m } }, Ct)).Error.ShouldBe(OrderPaymentFailure.IdempotencyKeyReused);
        (await handler.AuthorizeAsync(Request("key-1") with { CustomerId = "cust-2" }, Ct)).Error.ShouldBe(OrderPaymentFailure.IdempotencyKeyReused);
        _provider.Authorizations.ShouldBe(1);
    }

    [Fact]
    public async Task A_card_number_is_refused_before_anything_is_saved_or_sent()
    {
        var result = await Handler().AuthorizeAsync(Request("key-1") with { PaymentMethodToken = "4242 4242 4242 4242" }, Ct);

        result.Error.ShouldBe(OrderPaymentFailure.InvalidPaymentMethod);
        _store.Attempts.ShouldBeEmpty();
        _provider.Authorizations.ShouldBe(0);
    }

    [Theory]
    [InlineData(0, "cust-1", "key-1")]
    [InlineData(10, " ", "key-1")]
    [InlineData(10, "cust-1", "")]
    public async Task Invalid_requests_are_refused(decimal amount, string customer, string key)
    {
        var result = await Handler().AuthorizeAsync(new OrderPaymentRequest(_orderId, customer, key, _total with { Amount = amount }, "pm_test"), Ct);

        result.Error.ShouldBe(OrderPaymentFailure.InvalidRequest);
        _store.Attempts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Resuming_looks_an_open_attempt_up_leaves_final_ones_alone_and_knows_only_the_owners_keys()
    {
        _provider.OnAuthorize = _ => Result<PaymentSnapshot, ProviderError>.Failure(new ProviderError(ProviderErrorKind.Unknown, "stub"));
        _provider.OnLookup = reference => new PaymentLookup(Snapshot(reference, PaymentState.Authorized).Value);
        var handler = Handler();
        var id = (await handler.AuthorizeAsync(Request("key-1"), Ct)).Value.PaymentId;

        var resumed = await handler.ResumeAsync(_orderId, "cust-1", "key-1", "trace-2", Ct);
        var again = await handler.ResumeAsync(_orderId, "cust-1", "key-1", "trace-3", Ct);

        resumed.ShouldBe(new OrderPaymentResult(id, OrderPaymentStatus.Authorized, _total));
        again.ShouldBe(resumed);
        (await handler.ResumeAsync(_orderId, "cust-1", "key-2", null, Ct)).ShouldBeNull();
        (await handler.ResumeAsync(_orderId, "cust-2", "key-1", null, Ct)).ShouldBeNull();
        _provider.Lookups.ShouldBe(1);
        _store.Attempts.Single().Events[^1].CorrelationId.ShouldBe("trace-2");
    }

    [Fact]
    public void Tokens_and_customer_actions_are_never_printed()
    {
        // A fixed order id: a random one could contain "4242" by chance.
        var request = Request("key-1") with { OrderId = Guid.Parse("11111111-1111-1111-1111-111111111111"), PaymentMethodToken = "4242424242424242" };
        var result = new OrderPaymentResult(Guid.NewGuid(), OrderPaymentStatus.ActionRequired, _total, CustomerAction: "secret_live_1");

        request.ToString().ShouldNotContain("4242");
        request.ToString().ShouldContain("[redacted]");
        result.ToString().ShouldNotContain("secret_live_1");
    }

    [Fact]
    public async Task No_attempt_starts_once_the_order_has_had_its_maximum_and_the_provider_is_not_called()
    {
        _provider.OnAuthorize = details => Snapshot(details.Reference, PaymentState.Declined);
        var handler = Handler(new PaymentAttemptLimits { MaxAttemptsPerOrder = 3 });
        for (var i = 1; i <= 3; i++)
        {
            (await handler.AuthorizeAsync(Request($"key-{i}"), Ct)).Value.Status.ShouldBe(OrderPaymentStatus.Declined);
        }

        var fourth = await handler.AuthorizeAsync(Request("key-4"), Ct);
        var replay = await handler.AuthorizeAsync(Request("key-1"), Ct);

        fourth.Error.ShouldBe(OrderPaymentFailure.AttemptLimitReached);
        _provider.Authorizations.ShouldBe(3); // never a fourth authorization
        _store.Attempts.Count.ShouldBe(3);
        replay.Value.Status.ShouldBe(OrderPaymentStatus.Declined); // replaying an existing attempt is never limited
    }

    [Fact]
    public async Task Repeated_refusals_are_recorded_and_put_the_customer_on_the_review_list_without_blocking()
    {
        _provider.OnAuthorize = details => Snapshot(details.Reference, PaymentState.Declined);
        var limits = new PaymentAttemptLimits { MaxAttemptsPerOrder = 1, AlertAfterTrips = 3 };
        var handler = Handler(limits);
        await handler.AuthorizeAsync(Request("key-1"), Ct);
        for (var i = 2; i <= 4; i++)
        {
            (await handler.AuthorizeAsync(Request($"key-{i}"), Ct)).Error.ShouldBe(OrderPaymentFailure.AttemptLimitReached);
        }

        var reviewList = await new PaymentAttemptReviewList(_store, _clock, Options.Create(limits)).FindAsync(Ct);
        var anotherOrder = await handler.AuthorizeAsync(Request("key-5") with { OrderId = Guid.NewGuid() }, Ct);

        _store.Trips.Count.ShouldBe(3);
        reviewList.ShouldBe([new CustomerTrips("cust-1", 3)]);
        anotherOrder.IsSuccess.ShouldBeTrue(); // on the review list, never blocked automatically (Q10)
    }

    [Fact]
    public async Task A_retried_refusal_is_one_trip_and_the_alert_fires_once_at_the_threshold()
    {
        _provider.OnAuthorize = details => Snapshot(details.Reference, PaymentState.Declined);
        var logger = new EventLogger();
        var handler = Handler(new PaymentAttemptLimits { MaxAttemptsPerOrder = 1, AlertAfterTrips = 2 }, logger);
        await handler.AuthorizeAsync(Request("key-1"), Ct);

        await handler.AuthorizeAsync(Request("key-2"), Ct);
        await handler.AuthorizeAsync(Request("key-2"), Ct); // the same refused request, retried
        var alertsAfterOne = logger.Events.Count(e => e == "PaymentAttemptLimitRepeated");
        await handler.AuthorizeAsync(Request("key-3"), Ct);
        await handler.AuthorizeAsync(Request("key-4"), Ct);

        _store.Trips.Select(t => t.IdempotencyKey).ShouldBe(["key-2", "key-3", "key-4"]);
        alertsAfterOne.ShouldBe(0);
        logger.Events.Count(e => e == "PaymentAttemptLimitRepeated").ShouldBe(1); // at the second trip only
        logger.Events.Count(e => e == "PaymentAttemptLimitReached").ShouldBe(4); // every refusal is a security event
    }

    [Fact]
    public async Task The_refusal_stands_when_its_trip_cannot_be_recorded()
    {
        _provider.OnAuthorize = details => Snapshot(details.Reference, PaymentState.Declined);
        var handler = Handler(new PaymentAttemptLimits { MaxAttemptsPerOrder = 1 });
        await handler.AuthorizeAsync(Request("key-1"), Ct);
        _store.FailNextSave = true;

        var refused = await handler.AuthorizeAsync(Request("key-2"), Ct);

        refused.Error.ShouldBe(OrderPaymentFailure.AttemptLimitReached);
        _store.Trips.ShouldBeEmpty();
        _provider.Authorizations.ShouldBe(1);
    }

    [Fact]
    public void The_approved_defaults_apply_until_operations_change_them() =>
        new PaymentAttemptLimits().ShouldSatisfyAllConditions(
            l => l.MaxAttemptsPerOrder.ShouldBe(5),
            l => l.MaxAttemptsPerCustomerPerDay.ShouldBe(10),
            l => l.AlertAfterTrips.ShouldBe(3));

    [Fact]
    public async Task A_customer_is_limited_across_orders_within_24_hours_and_the_window_moves_on()
    {
        _provider.OnAuthorize = details => Snapshot(details.Reference, PaymentState.Declined);
        var handler = Handler(new PaymentAttemptLimits { MaxAttemptsPerCustomerPerDay = 2 });
        await handler.AuthorizeAsync(Request("k1") with { OrderId = Guid.NewGuid() }, Ct);
        await handler.AuthorizeAsync(Request("k2") with { OrderId = Guid.NewGuid() }, Ct);

        var third = await handler.AuthorizeAsync(Request("k3") with { OrderId = Guid.NewGuid() }, Ct);
        var otherCustomer = await handler.AuthorizeAsync(Request("k4") with { OrderId = Guid.NewGuid(), CustomerId = "cust-2" }, Ct);
        _clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromSeconds(1));
        var nextDay = await handler.AuthorizeAsync(Request("k5") with { OrderId = Guid.NewGuid() }, Ct);

        third.Error.ShouldBe(OrderPaymentFailure.AttemptLimitReached);
        otherCustomer.IsSuccess.ShouldBeTrue();
        nextDay.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task F29_an_amount_the_provider_cannot_charge_exactly_starts_no_attempt_and_counts_no_limit()
    {
        _provider.OnAuthorize = details => Snapshot(details.Reference, PaymentState.Declined);
        var handler = Handler(new PaymentAttemptLimits { MaxAttemptsPerOrder = 1 });
        await handler.AuthorizeAsync(Request("key-1"), Ct); // the order's only allowed attempt, declined
        _provider.Chargeable = _ => false;

        var refused = await handler.AuthorizeAsync(Request("key-2"), Ct);

        // Refused before the limits are even counted: no attempt, no provider call, no limit trip.
        refused.Error.ShouldBe(OrderPaymentFailure.PaymentNotAvailable);
        (_provider.Authorizations, _store.Attempts.Count, _store.Trips.Count).ShouldBe((1, 1, 0));
    }

    private AuthorizeOrderPaymentHandler Handler(PaymentAttemptLimits? limits = null, ILogger<AuthorizeOrderPaymentHandler>? logger = null) => new(
        _store,
        new PaymentOperations(_provider, _clock, NullLogger<PaymentOperations>.Instance),
        _clock,
        Options.Create(new PaymentReconciliationOptions { NotFoundConclusiveAfter = _window }),
        Options.Create(limits ?? new PaymentAttemptLimits()),
        logger);

    private static OrderPaymentRequest Request(string key) => new(_orderId, "cust-1", key, _total, "pm_test");

    private static Result<PaymentSnapshot, ProviderError> Snapshot(PaymentReference reference, PaymentState state) =>
        Result<PaymentSnapshot, ProviderError>.Success(new PaymentSnapshot(
            reference, new ProviderPaymentRef("stub", $"pi_{reference.Value}"), state, _total, _total with { Amount = 0m }, _total with { Amount = 0m }));

    private static Result<PaymentSnapshot, ProviderError> Ok(PaymentSnapshot payment) => Result<PaymentSnapshot, ProviderError>.Success(payment);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class EventLogger : ILogger<AuthorizeOrderPaymentHandler>
    {
        public List<string> Events { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Events.Add(eventId.Name ?? string.Empty);
    }
}
