using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.Integrations.Payments.Mock;
using TravelBooking.Integrations.Payments.Mock.Persistence;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Orders.Infrastructure;
using TravelBooking.Modules.Payments.Contracts;
using TravelBooking.Modules.Payments.Infrastructure;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// F-80 (ADM-17, ADR 0040): staff list and replay outbox messages the dispatcher gave up on, over HTTP with a real SQL
/// Server. A replay only makes the message due again: the handlers' inbox keeps it to one effect, a message that is
/// not given up on is refused, and each replay is audited. The list never shows a payload.
/// </summary>
public sealed class OutboxReplayTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _orders = "/api/admin/v1/outbox/orders/dead-letters";
    private const string _payments = "/api/admin/v1/outbox/payments/dead-letters";
    private const string _customer = "test-customer-outbox";
    private static readonly Money _price = new(540m, new CurrencyCode("XTS"));

    [Fact]
    public async Task F80_a_replayed_capture_captures_once()
    {
        var (order, paymentId) = await AuthorizedOrder();
        var message = await DeadLetter(new OrderPaymentCaptureRequested(Guid.NewGuid(), api.Clock.GetUtcNow(), order.Id, paymentId, order.Total, "test-trace"));

        using var replay = await Replay(_orders, message.Id, "TICKET-80");
        replay.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await Read(replay)).GetProperty("messageId").GetGuid().ShouldBe(message.Id);
        await Run(_ordersOutbox);

        (await LoadMessage(message.Id)).ProcessedAt.ShouldNotBeNull();
        (await CaptureRequestedAt(paymentId)).ShouldNotBeNull();
        (await MockCaptures(paymentId)).ShouldBe((0, 0m)); // recorded, not yet captured
        await Run(_paymentsOutbox);
        await Run(_paymentsReconciliation);
        await Run(_paymentsOutbox);

        (await MockCaptures(paymentId)).ShouldBe((1, order.Total.Amount)); // one capture of the order total
        using var again = await Replay(_orders, message.Id, "TICKET-80");
        (await Problem(again)).ShouldBe((HttpStatusCode.Conflict, "not-dead-lettered"));
        (await Read(again)).GetProperty("state").GetString().ShouldBe("Processed");

        // Running every job again captures nothing more.
        await Run(_ordersOutbox);
        await Run(_paymentsOutbox);
        await Run(_paymentsReconciliation);
        (await MockCaptures(paymentId)).ShouldBe((1, order.Total.Amount));
    }

    [Fact]
    public async Task F80_replay_of_already_consumed_event_is_noop()
    {
        var (order, paymentId) = await AuthorizedOrder();
        var message = await DeadLetter(new OrderPaymentCaptureRequested(Guid.NewGuid(), api.Clock.GetUtcNow(), order.Id, paymentId, order.Total, "test-trace"));
        (await Replay(_orders, message.Id, "TICKET-80")).Dispose();
        await Run(_ordersOutbox);
        var events = await PaymentEvents(paymentId);

        // The handler took it, but marking the message processed was lost, and it was given up on again.
        await MarkGivenUp(message.Id);
        using var replay = await Replay(_orders, message.Id, "TICKET-81");
        replay.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await Run(_ordersOutbox);

        (await PaymentEvents(paymentId)).ShouldBe(events); // the inbox: no second capture request
        (await LoadMessage(message.Id)).ProcessedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task F80_parallel_replays_one_202_one_409_one_audit_row()
    {
        var (order, _) = await AuthorizedOrder();
        var message = await DeadLetter(new OrderPaymentReleaseRequested(Guid.NewGuid(), api.Clock.GetUtcNow(), order.Id, Guid.NewGuid(), "test", "test-trace"));

        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Replay(_orders, message.Id, "TICKET-82")));

        responses.Count(r => r.StatusCode == HttpStatusCode.Accepted).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(2);
        var audits = await Audits(message.Id);
        audits.Count.ShouldBe(1);
        audits[0].Action.ShouldBe(OutboxDeadLetters<OrdersDbContext>.ReplayAction);
        audits[0].Actor.ShouldStartWith("staff:"); // the staff member, by our id
        audits[0].After.ShouldBe("Replayed; TICKET-82");
        var stored = await LoadMessage(message.Id);
        (stored.FailedAt, stored.Attempts).ShouldBe((null, 0));
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task F80_list_never_returns_payload()
    {
        var (order, paymentId) = await AuthorizedOrder();
        var message = await DeadLetter(new OrderPaymentCaptureRequested(Guid.NewGuid(), api.Clock.GetUtcNow(), order.Id, paymentId, order.Total, "test-trace"));

        JsonElement? found = null;
        string? cursor = null;
        do
        {
            using var page = await Send(HttpMethod.Get, $"{_orders}?limit=2" + (cursor is null ? string.Empty : $"&cursor={cursor}"), Staff());
            page.StatusCode.ShouldBe(HttpStatusCode.OK);
            var text = await page.Content.ReadAsStringAsync(Ct);
            text.ShouldNotContain("payload", Case.Insensitive);
            text.ShouldNotContain(paymentId.ToString()); // in the payload only
            var body = JsonDocument.Parse(text).RootElement.Clone();
            found ??= body.GetProperty("messages").EnumerateArray().Cast<JsonElement?>().FirstOrDefault(m => m!.Value.GetProperty("messageId").GetGuid() == message.Id);
            cursor = body.GetProperty("nextCursor").GetString();
        }
        while (found is null && cursor is not null);

        found.ShouldNotBeNull();
        found.Value.GetProperty("orderId").GetGuid().ShouldBe(order.Id);
        found.Value.GetProperty("attempts").GetInt32().ShouldBe(10);
        found.Value.GetProperty("lastError").GetString().ShouldBe("System.TimeoutException");
        (await Problem(await Send(HttpMethod.Get, $"{_orders}?cursor=not-a-cursor", Staff()))).ShouldBe((HttpStatusCode.BadRequest, "invalid-cursor"));
        (await Problem(await Send(HttpMethod.Get, $"{_orders}?limit=51", Staff()))).ShouldBe((HttpStatusCode.BadRequest, "invalid-query"));
    }

    [Fact]
    public async Task F80_a_pending_message_or_an_unknown_one_is_not_replayed()
    {
        var (order, _) = await AuthorizedOrder();
        var pending = await DeadLetter(new OrderPaymentReleaseRequested(Guid.NewGuid(), api.Clock.GetUtcNow(), order.Id, Guid.NewGuid(), "test", "test-trace"), givenUp: false);

        using var notGivenUp = await Replay(_orders, pending.Id, "TICKET-83");
        using var unknown = await Replay(_payments, Guid.NewGuid(), "TICKET-83");
        using var noReason = await Replay(_orders, pending.Id, "x");

        (await Problem(notGivenUp)).ShouldBe((HttpStatusCode.Conflict, "not-dead-lettered"));
        (await Read(notGivenUp)).GetProperty("state").GetString().ShouldBe("Pending");
        (await Problem(unknown)).ShouldBe((HttpStatusCode.NotFound, "outbox-message-not-found"));
        noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Audits(pending.Id)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(_orders)]
    [InlineData(_payments)]
    public async Task F80_permission_matrix(string deadLetters)
    {
        var replay = $"{deadLetters}/{Guid.NewGuid()}/replay";
        var customer = TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow);
        foreach (var (method, url, body) in new[] { (HttpMethod.Get, deadLetters, (object?)null), (HttpMethod.Post, replay, new { reason = "TICKET-84" }) })
        {
            foreach (var token in new string?[] { null, customer, TestStaffTokens.For(TestStaffTokens.Operations, mfa: false) })
            {
                using var refused = await Send(method, url, token, body);
                refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            }

            foreach (var role in new[] { TestStaffTokens.Finance, TestStaffTokens.Commercial, TestStaffTokens.Privacy, TestStaffTokens.Unassigned })
            {
                using var forbidden = await Send(method, url, TestStaffTokens.For(role), body);
                forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            }

            using var operations = await Send(method, url, Staff(), body);
            operations.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.NotFound); // allowed: an unknown message is 404
        }
    }

    // The fix in this change: a pending release request is found by its declared event name, not its CLR name.
    [Fact]
    public async Task IsReleaseRequestPending_counts_declared_name()
    {
        var (order, paymentId) = await AuthorizedOrder();
        using (var scope = api.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IOrderStore>();
            (await store.IsReleaseRequestPendingAsync(paymentId, Ct)).ShouldBeFalse();
            store.Publish(new OrderPaymentReleaseRequested(Guid.NewGuid(), api.Clock.GetUtcNow(), order.Id, paymentId, "test", "test-trace"), "test-trace");
            (await store.TrySaveAsync(Ct)).ShouldBeTrue();
        }

        using var check = api.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<OutboxMessage>().AsNoTracking()
            .SingleAsync(m => m.Payload.Contains(paymentId.ToString()), Ct)).Type.ShouldBe(IntegrationEventNames.Of<OrderPaymentReleaseRequested>());
        (await check.ServiceProvider.GetRequiredService<IOrderStore>().IsReleaseRequestPendingAsync(paymentId, Ct)).ShouldBeTrue();
    }

    // ---------- Helpers ----------

    private const string _ordersOutbox = "orders.outbox";
    private const string _paymentsOutbox = "payments.outbox";
    private const string _paymentsReconciliation = "payments.reconcile-attempts";

    private static string Staff() => TestStaffTokens.For(TestStaffTokens.Operations);

    private async Task<(Order Order, Guid PaymentId)> AuthorizedOrder()
    {
        using var scope = api.Services.CreateScope();
        var now = api.Clock.GetUtcNow();
        var order = Order.CreateForFlight(_customer, $"order-{Guid.NewGuid():N}", Guid.NewGuid(), ItemPrice.WithoutCharges(_price), now.AddMinutes(30), null,
            new TransitionContext(now, CreateOrderHandler.Actor(_customer), "test-trace"));
        (await scope.ServiceProvider.GetRequiredService<IOrderStore>().TryAddAsync(order, Ct)).ShouldBeTrue();
        var payment = await scope.ServiceProvider.GetRequiredService<IOrderPayments>()
            .AuthorizeAsync(new OrderPaymentRequest(order.Id, _customer, $"pay-{Guid.NewGuid():N}", order.Total, MockPaymentMethods.Approved, "test-trace"), Ct);
        return (order, payment.Value.PaymentId);
    }

    // An Orders outbox message the dispatcher gave up on after its ten attempts (or, with givenUp false, still due later).
    private async Task<OutboxMessage> DeadLetter<TEvent>(TEvent integrationEvent, bool givenUp = true)
        where TEvent : IIntegrationEvent
    {
        var message = OutboxMessage.From(integrationEvent, "test-trace");
        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
            db.Set<OutboxMessage>().Add(message);
            await db.SaveChangesAsync(Ct);
        }

        if (givenUp)
        {
            await MarkGivenUp(message.Id);
        }
        else
        {
            await Update(message.Id, api.Clock.GetUtcNow().AddHours(1), null, 3);
        }

        return await LoadMessage(message.Id);
    }

    private Task MarkGivenUp(Guid id) => Update(id, api.Clock.GetUtcNow().AddMinutes(5), api.Clock.GetUtcNow(), 10);

    private async Task Update(Guid id, DateTimeOffset nextAttemptAt, DateTimeOffset? failedAt, int attempts)
    {
        using var scope = api.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<OutboxMessage>().Where(m => m.Id == id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(m => m.ProcessedAt, (DateTimeOffset?)null)
                .SetProperty(m => m.FailedAt, failedAt)
                .SetProperty(m => m.Attempts, attempts)
                .SetProperty(m => m.NextAttemptAt, nextAttemptAt)
                .SetProperty(m => m.LastError, "System.TimeoutException"), Ct);
    }

    private Task<HttpResponseMessage> Replay(string deadLetters, Guid id, string reason) =>
        Send(HttpMethod.Post, $"{deadLetters}/{id}/replay", Staff(), new { reason });

    private async Task<int> Run(string job)
    {
        using var scope = api.Services.CreateScope();
        var schedule = api.Services.GetServices<BackgroundJobSchedule>().Single(s => s.Name == job);
        return await ((IBackgroundJob)scope.ServiceProvider.GetRequiredService(schedule.JobType)).RunOnceAsync(Ct);
    }

    private async Task<OutboxMessage> LoadMessage(Guid id)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<OutboxMessage>().AsNoTracking().SingleAsync(m => m.Id == id, Ct);
    }

    private async Task<DateTimeOffset?> CaptureRequestedAt(Guid paymentId)
    {
        using var scope = api.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == paymentId, Ct)).CaptureRequestedAt;
    }

    // The captures the mock provider made for this attempt (one operation row per capture key), and the amount it holds as captured.
    private async Task<(int Captures, decimal Captured)> MockCaptures(Guid paymentId)
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MockPaymentsDbContext>();
        var reference = paymentId.ToString("N");
        var captures = await db.Operations.AsNoTracking().CountAsync(o => o.Operation.StartsWith("capture|" + reference + "|"), Ct);
        var payment = await db.Payments.AsNoTracking().SingleAsync(p => p.Reference == reference, Ct);
        return (captures, payment.Captured);
    }

    private async Task<List<string>> PaymentEvents(Guid paymentId)
    {
        using var scope = api.Services.CreateScope();
        var attempt = await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().PaymentAttempts.AsNoTracking()
            .Include(a => a.Events).SingleAsync(a => a.Id == paymentId, Ct);
        return [.. attempt.Events.Select(e => $"{e.ToStatus}: {e.Reason}")];
    }

    private async Task<List<AuditEntry>> Audits(Guid messageId)
    {
        using var scope = api.Services.CreateScope();
        var target = $"outbox-message:{messageId}";
        return await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<AuditEntry>().AsNoTracking()
            .Where(a => a.Target == target).ToListAsync(Ct);
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string url, string? token, object? body = null)
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<(HttpStatusCode, string?)> Problem(HttpResponseMessage response) =>
        (response.StatusCode, (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Type);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
