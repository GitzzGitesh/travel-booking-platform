using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.BuildingBlocks.Providers;
using TravelBooking.Integrations.Flights.Mock;
using TravelBooking.Integrations.Payments.Mock;
using TravelBooking.Modules.Notifications.Application;
using TravelBooking.Modules.Notifications.Domain;
using TravelBooking.Modules.Notifications.Infrastructure;
using TravelBooking.Modules.Notifications.Ports;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Orders.Infrastructure;
using TravelBooking.Modules.Payments.Application;
using TravelBooking.Modules.Payments.Domain;
using TravelBooking.Modules.Payments.Infrastructure;
using TravelBooking.Modules.Payments.Ports;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// The first bookable flight path end to end, over HTTP with a real SQL Server, the mock supplier and the mock payment
/// provider (ADR 0005, ADR 0021): travellers complete → revalidate → authorize → book → capture only after a confirmed
/// booking. Unknown booking outcomes are looked up by the Worker's reconciliation, never booked again; a booking that
/// failed releases the hold; nothing is charged twice (F-10, F-11, F-12, F-23, F-25, F-30, F-32).
/// </summary>
public sealed class CheckoutBookingTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    [Fact]
    public async Task A_complete_checkout_books_the_flight_and_charges_only_after_the_booking_is_confirmed()
    {
        var token = Token();
        var order = await ReadyOrder(token);

        using var checkout = await Checkout(token, order, NewKey());

        checkout.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await Read(checkout);
        (body.GetProperty("outcome").GetString(), body.GetProperty("payment").GetString()).ShouldBe(("Booked", "Accepted"));
        var item = body.GetProperty("order").GetProperty("items")[0];
        (item.GetProperty("status").GetString(), item.GetProperty("ticketing").GetString()).ShouldBe(("Confirmed", "Issued"));
        item.GetProperty("bookingReference").GetString().ShouldNotBeNullOrEmpty();

        // BUG-002: the order page says what was booked (the flights, local times as booked), not only its price and status.
        using var mine = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", token);
        var flight = (await Read(mine)).GetProperty("items")[0].GetProperty("flight");
        var segment = flight.GetProperty("legs")[0].GetProperty("segments")[0];
        (segment.GetProperty("origin").GetString(), segment.GetProperty("destination").GetString()).ShouldBe(("LHR", "JFK"));
        segment.GetProperty("departureLocal").GetString()!.ShouldMatch(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}$"); // as search sends it
        (segment.GetProperty("originTimeZone").GetString(), segment.GetProperty("destinationTimeZone").GetString())
            .ShouldBe(("Europe/London", "America/New_York")); // local times keep their airports' zones
        flight.GetProperty("adults").GetInt32().ShouldBe(1);

        // CUS-04, F-135: the airline's name from Flights' reference data; the mock's synthetic ZZ is not in it, so only its code.
        (segment.GetProperty("marketingCarrier").GetString(), segment.GetProperty("marketingCarrierName").ValueKind).ShouldBe(("ZZ", JsonValueKind.Null));
        using (var named = api.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.AddSingleton<TravelBooking.Modules.Flights.Application.IAirlineDirectory>(new OneAirline("ZZ", "Zulu Air")))))
        {
            using var namedClient = named.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/orders/{order}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var namedOrder = await namedClient.SendAsync(request, TestContext.Current.CancellationToken);
            (await Read(namedOrder)).GetProperty("items")[0].GetProperty("flight").GetProperty("legs")[0].GetProperty("segments")[0]
                .GetProperty("marketingCarrierName").GetString().ShouldBe("Zulu Air");
        }
        body.GetProperty("order").GetProperty("status").GetString().ShouldBe("Confirmed");

        var payment = await PaymentOf(order);
        payment.Status.ShouldBe(PaymentAttemptStatus.Authorized); // not charged yet: the charge goes through the outbox
        await Run("orders.outbox");
        await Run(ReconcilePaymentAttemptsJob.Name);

        payment = await PaymentOf(order);
        (payment.Status, payment.CaptureAmount).ShouldBe((PaymentAttemptStatus.Captured, payment.Amount));

        // ADR 0036: the supplier booked it, then issued its tickets, and only then was it charged.
        var stored = (await LoadOrder(order)).Items[0];
        stored.Status.ShouldBe(OrderItemStatus.Fulfilled);
        stored.TicketNumbers.ShouldNotBeNull().ShouldMatch("^999[0-9]{10}$");
        stored.TicketingDeadline.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_repeated_or_parallel_checkout_books_once_and_charges_once()
    {
        var token = Token();
        var order = await ReadyOrder(token);
        var key = NewKey();

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Checkout(token, order, key)));
        using var replay = await Checkout(token, order, key);

        // Each answer is the outcome, or "try again", or (a duplicate arriving while the first is still paying) 409
        // payment-in-progress: never a second effect. Anything else is reported with its problem type.
        foreach (var response in responses)
        {
            var answer = response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable
                ? $"{(int)response.StatusCode} {(await Problem(response)).Item2}"
                : ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
            answer.ShouldBeOneOf("200", "202", "503 try-again", "409 payment-in-progress");
        }

        (await Read(replay)).GetProperty("outcome").GetString().ShouldBe("Booked");
        var stored = await LoadOrder(order);
        stored.Timeline.Count(e => e is { FromStatus: "Booking", ToStatus: "Confirmed" }).ShouldBe(1); // one booking transition
        (await CountOutbox(order, "OrderPaymentCaptureRequested")).ShouldBe(1);
        (await CountPayments(order)).ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    // An order is read by separate queries (order, items, timeline). A change committed between them must never give a
    // torn order (items from after the change on an order row from before it), which made a duplicate checkout answer
    // order-not-payable: the store loads it again.
    [Fact]
    public async Task An_order_changed_while_it_is_being_loaded_is_loaded_again_never_torn()
    {
        var orderId = await ReadyOrder(Token());
        var lookupAt = api.Clock.GetUtcNow().AddMinutes(5);
        var interceptor = new CommitBeforeItemsQuery(async () =>
        {
            using var scope = api.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IOrderStore>();
            var order = (await store.FindAsync(orderId, Ct))!;
            order.RecordBookingLookup(order.Items[0].Id, api.Clock.GetUtcNow(), lookupAt);
            (await store.TrySaveAsync(Ct)).ShouldBeTrue();
        });
        using var services = api.Services.CreateScope();
        var options = services.ServiceProvider.GetRequiredService<DbContextOptions<OrdersDbContext>>();
        await using var db = new OrdersDbContext(new DbContextOptionsBuilder<OrdersDbContext>(options).AddInterceptors(interceptor).Options);

        var loaded = (await new SqlOrderStore(db).FindAsync(orderId, Ct))!;

        interceptor.Fired.ShouldBeTrue();
        var stored = await LoadOrder(orderId);
        (loaded.Revision, loaded.Items[0].NextBookingLookupAt).ShouldBe((stored.Revision, lookupAt)); // all from after the change
    }

    [Fact]
    public async Task An_order_lookup_by_idempotency_key_is_never_torn_either_and_a_load_that_never_settles_gives_up()
    {
        var orderId = await ReadyOrder(Token());
        var stored = await LoadOrder(orderId);
        var changes = 0;
        async Task Change()
        {
            changes++;
            using var scope = api.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IOrderStore>();
            var order = (await store.FindAsync(orderId, Ct))!;
            order.RecordBookingLookup(order.Items[0].Id, api.Clock.GetUtcNow(), api.Clock.GetUtcNow().AddMinutes(changes));
            (await store.TrySaveAsync(Ct)).ShouldBeTrue();
        }

        using var services = api.Services.CreateScope();
        var options = services.ServiceProvider.GetRequiredService<DbContextOptions<OrdersDbContext>>();
        var once = new CommitBeforeItemsQuery(Change);
        await using (var db = new OrdersDbContext(new DbContextOptionsBuilder<OrdersDbContext>(options).AddInterceptors(once).Options))
        {
            var loaded = (await new SqlOrderStore(db).FindByIdempotencyKeyAsync(stored.CustomerId, stored.IdempotencyKey, Ct))!;
            (loaded.Revision, loaded.Items[0].NextBookingLookupAt).ShouldBe(((await LoadOrder(orderId)).Revision, api.Clock.GetUtcNow().AddMinutes(1)));
        }

        var always = new CommitBeforeItemsQuery(Change, everyTime: true);
        await using (var db = new OrdersDbContext(new DbContextOptionsBuilder<OrdersDbContext>(options).AddInterceptors(always).Options))
        {
            (await Should.ThrowAsync<OrderKeptChangingException>(() => new SqlOrderStore(db).FindAsync(orderId, Ct))).OrderId.ShouldBe(orderId);
        }

        changes.ShouldBe(1 + SqlOrderStore.MaxLoadAttempts);
    }

    // Commits a change just before an items query runs (after the order row was read, before its items): once, or every time.
    // ADR 0027: a decision whose order load is retried (another change committed meanwhile) keeps its case tracked: the
    // case is loaded after the order, so its decision is saved with the refund request, never lost while the rest is saved.
    [Fact]
    public async Task A_refund_decision_while_the_order_changes_is_saved_whole_never_half()
    {
        var (order, _) = await CapturedOrder();
        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Goodwill", amount = "5", reason = "TICKET-801" }, NewKey());
        var caseId = (await Read(opened)).GetProperty("caseId").GetGuid();
        var interceptor = new CommitBeforeItemsQuery(async () =>
        {
            using var scope = api.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IOrderStore>();
            var concurrent = (await store.FindAsync(order, Ct))!;
            concurrent.NoteRefund([], "A concurrent change", new TransitionContext(api.Clock.GetUtcNow(), "test", null), null);
            (await store.TrySaveAsync(Ct)).ShouldBeTrue();
        });
        using var services = api.Services.CreateScope();
        var options = services.ServiceProvider.GetRequiredService<DbContextOptions<OrdersDbContext>>();
        await using var db = new OrdersDbContext(new DbContextOptionsBuilder<OrdersDbContext>(options).AddInterceptors(interceptor).Options);
        var handler = new RefundCaseHandler(new SqlOrderStore(db), new SqlRefundCaseStore(db), new SqlCancellationRequestStore(db),
            services.ServiceProvider.GetRequiredService<TravelBooking.Modules.Payments.Contracts.IOrderPayments>(), services.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<RefundOptions>>(),
            services.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<TicketingOptions>>(), services.ServiceProvider.GetRequiredService<FlightCancellations>(),
            api.Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<RefundCaseHandler>.Instance);

        var (outcome, _) = await handler.DecideAsync(caseId, approve: true, "TICKET-801 checked", new RefundActor("finance-801", "account-finance-801"),
            isChecker: true, new TravelBooking.BuildingBlocks.Audit.AuditSource("trace-801", null, null), Ct);

        interceptor.Fired.ShouldBeTrue();
        outcome.ShouldBe(RefundCaseOutcome.Done);
        using var check = api.Services.CreateScope();
        var stored = await check.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<RefundCase>().AsNoTracking().SingleAsync(c => c.Id == caseId, Ct);
        stored.Status.ShouldBe(RefundCaseStatus.Approved); // the decision itself is saved, with its refund request
        (await CountOutbox(order, "OrderRefundRequested")).ShouldBe(1);
    }

    // ADR 0027: Payments' outcome settles the case even when its order load is retried; never "consumed" with the case
    // left Approved (the event would not come again).
    [Fact]
    public async Task A_refund_outcome_while_the_order_changes_settles_the_case_with_its_inbox_mark()
    {
        var (order, price) = await CapturedOrder();
        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Goodwill", amount = "5", reason = "TICKET-802" }, NewKey());
        var caseId = (await Read(opened)).GetProperty("caseId").GetGuid();
        (await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/decision", Staff(TestStaffTokens.Finance),
            new { approve = true, reason = "TICKET-802 checked" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var interceptor = new CommitBeforeItemsQuery(async () =>
        {
            using var scope = api.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IOrderStore>();
            var concurrent = (await store.FindAsync(order, Ct))!;
            concurrent.NoteRefund([], "A concurrent change", new TransitionContext(api.Clock.GetUtcNow(), "test", null), null);
            (await store.TrySaveAsync(Ct)).ShouldBeTrue();
        });
        using var services = api.Services.CreateScope();
        var options = services.ServiceProvider.GetRequiredService<DbContextOptions<OrdersDbContext>>();
        await using var db = new OrdersDbContext(new DbContextOptionsBuilder<OrdersDbContext>(options).AddInterceptors(interceptor).Options);
        var handler = new TravelBooking.Modules.Orders.Application.PaymentRefundSettledHandler(new SqlOrderStore(db), new SqlRefundCaseStore(db), api.Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TravelBooking.Modules.Orders.Application.PaymentRefundSettledHandler>.Instance);
        var settled = new TravelBooking.Modules.Payments.Contracts.PaymentRefundSettled(Guid.NewGuid(), api.Clock.GetUtcNow(), order, Guid.NewGuid(), caseId,
            new Money(5m, price.Currency), Succeeded: true, "trace-802");

        await handler.HandleAsync(settled, Ct);

        interceptor.Fired.ShouldBeTrue();
        using var check = api.Services.CreateScope();
        var orders = check.ServiceProvider.GetRequiredService<OrdersDbContext>();
        (await orders.Set<RefundCase>().AsNoTracking().SingleAsync(c => c.Id == caseId, Ct)).Status.ShouldBe(RefundCaseStatus.Refunded);
        (await orders.Set<InboxMessage>().AsNoTracking().CountAsync(m => m.MessageId == settled.EventId, Ct)).ShouldBe(1);
        (await LoadOrder(order)).Timeline.ShouldContain(e => e.Reason.Contains($"Refund case {caseId:N} refunded", StringComparison.Ordinal));
    }

    // A retried order load detaches only the order's own torn copy: a case the caller loaded BEFORE the order stays
    // tracked, and its change is saved (the class of bug fixed in the refund handlers can no longer lose a change).
    [Fact]
    public async Task A_retried_order_load_keeps_what_was_loaded_before_it_tracked()
    {
        var (order, _) = await CapturedOrder();
        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Goodwill", amount = "5", reason = "TICKET-901" }, NewKey());
        var caseId = (await Read(opened)).GetProperty("caseId").GetGuid();
        var interceptor = new CommitBeforeItemsQuery(async () =>
        {
            using var scope = api.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IOrderStore>();
            var concurrent = (await store.FindAsync(order, Ct))!;
            concurrent.NoteRefund([], "A concurrent change", new TransitionContext(api.Clock.GetUtcNow(), "test", null), null);
            (await store.TrySaveAsync(Ct)).ShouldBeTrue();
        });
        using var services = api.Services.CreateScope();
        var options = services.ServiceProvider.GetRequiredService<DbContextOptions<OrdersDbContext>>();
        await using var db = new OrdersDbContext(new DbContextOptionsBuilder<OrdersDbContext>(options).AddInterceptors(interceptor).Options);
        var orders = new SqlOrderStore(db);

        var refundCase = (await new SqlRefundCaseStore(db).FindAsync(caseId, Ct))!; // the case first, on purpose
        var loaded = (await orders.FindAsync(order, Ct))!;                           // then the order, read twice

        interceptor.Fired.ShouldBeTrue();
        db.Entry(refundCase).State.ShouldBe(EntityState.Unchanged); // still tracked
        // Nothing of the torn first read is left tracked: exactly the reloaded order, its items and their owned values.
        db.ChangeTracker.Entries<Order>().ShouldHaveSingleItem().Entity.ShouldBeSameAs(loaded);
        db.ChangeTracker.Entries<OrderItem>().Select(e => e.Entity).ShouldBe(loaded.Items, ignoreOrder: true);
        var owned = db.ChangeTracker.Entries().Where(e => e.Metadata.IsOwned()).Select(e => e.Entity).ToList();
        owned.ShouldNotBeEmpty(); // the items' traveller needs (owned)
        owned.ShouldAllBe(o => loaded.Items.Any(i => ReferenceEquals(i.TravellerNeeds, o)));
        refundCase.Approve("finance-901", "account-finance-901", "TICKET-901 checked", api.Clock.GetUtcNow()).ShouldBeNull();
        loaded.NoteRefund([], "Approved in the same unit of work", new TransitionContext(api.Clock.GetUtcNow(), "test", null), null);
        (await orders.TrySaveAsync(Ct)).ShouldBeTrue();
        using var check = api.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<RefundCase>().AsNoTracking().SingleAsync(c => c.Id == caseId, Ct))
            .Status.ShouldBe(RefundCaseStatus.Approved);
    }

    private sealed class CommitBeforeItemsQuery(Func<Task> change, bool everyTime = false) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public bool Fired { get; private set; }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if ((everyTime || !Fired) && command.CommandText.Contains("[FlightOrderItems]", StringComparison.Ordinal))
            {
                Fired = true;
                await change();
            }

            return result;
        }
    }

    // ADR 0024: the customer is told the outcome once, by email, from the settled order: the booking reference and the
    // amount charged, sent through the outbox and the Worker; repeating the jobs never sends it again.
    [Fact]
    public async Task A_confirmed_booking_sends_one_confirmation_with_its_reference_and_charge()
    {
        var token = Token();
        var order = await ReadyOrder(token, email: $"booker-{Guid.NewGuid():N}@example.com");
        (await Checkout(token, order, NewKey())).Dispose();

        await Run("orders.outbox");
        await Run("orders.outbox");
        await Run(SendNotificationsJob.Name);
        await Run(SendNotificationsJob.Name);

        var stored = await LoadOrder(order);
        var email = EmailsAbout(order).ShouldHaveSingleItem();
        email.Subject.ShouldBe("Your booking is confirmed");
        email.To.ShouldStartWith("booker-");
        email.TextBody.ShouldContain(stored.Items[0].SupplierLocator!);
        email.TextBody.ShouldContain($"Charged: {stored.Items[0].AgreedPrice.Amount} {stored.Items[0].AgreedPrice.Currency.Value}");
        // The travellers' names are not in the notice (the surname, matched exactly: a GUID can contain "ada").
        email.HtmlBody.ShouldNotContain("Lovelace", Case.Sensitive);
        email.TextBody.ShouldNotContain("Lovelace", Case.Sensitive);
        var notice = await NoticeFor(order);
        (notice.Kind, notice.Status, notice.Attempts).ShouldBe((NoticeTemplates.BookingConfirmed, NotificationStatus.Accepted, 1));
        notice.Values.ShouldNotContain("@"); // no address stored in the notifications schema
    }

    [Fact]
    public async Task A_failed_booking_tells_the_customer_nothing_was_charged()
    {
        var token = Token();
        var order = await ReadyOrder(token, MockBookingScenarios.RejectedFamilyName);
        (await Checkout(token, order, NewKey())).Dispose();

        await Run("orders.outbox");
        await Run(SendNotificationsJob.Name);

        var email = EmailsAbout(order).ShouldHaveSingleItem();
        email.Subject.ShouldBe("We could not complete your booking");
        email.TextBody.ShouldContain("Charged: Nothing");
    }

    // At least once, never twice (ADR 0024): a redelivered event finds the unique (event, kind) record and adds nothing; an
    // order with no contact any more (anonymised, or never given) is suppressed, and nothing is sent anywhere.
    [Fact]
    public async Task A_redelivered_event_records_one_notice_and_an_order_without_a_contact_is_suppressed()
    {
        var orderId = Guid.NewGuid(); // no travellers or contact were ever stored for it
        var settled = new OrderBookingSettled(Guid.NewGuid(), api.Clock.GetUtcNow(), orderId, BookingOutcome.NotBooked, [], null, "trace-1");
        foreach (var _ in new[] { 1, 2 })
        {
            using var scope = api.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<OrderBookingSettled>>().HandleAsync(settled, Ct);
        }

        await Run(SendNotificationsJob.Name);

        var notice = await NoticeFor(orderId);
        (notice.Status, notice.LastError, notice.Attempts).ShouldBe((NotificationStatus.Suppressed, "no-contact", 0));
        EmailsAbout(orderId).ShouldBeEmpty();
    }

    // The provider's answer decides: unknown → sent again later (backoff), refused → failed for good, a suppressed address →
    // suppressed.
    [Theory]
    [InlineData(RecordingEmailSender.UnknownDomain, "Pending")]
    [InlineData(RecordingEmailSender.RejectedDomain, "Failed")]
    [InlineData(RecordingEmailSender.SuppressedDomain, "Suppressed")]
    public async Task The_providers_answer_decides_what_happens_to_a_notice(string domain, string expected)
    {
        var token = Token();
        var order = await ReadyOrder(token, email: $"booker@{domain}");
        (await Checkout(token, order, NewKey())).Dispose();

        await Run("orders.outbox");
        await Run(SendNotificationsJob.Name);
        await Run(SendNotificationsJob.Name); // a retry is not due yet

        var notice = await NoticeFor(order);
        (notice.Status.ToString(), notice.Attempts).ShouldBe((expected, 1));
        EmailsAbout(order).ShouldBeEmpty();
    }

    // ---------- My trips and cancellation requests (ADR 0029) ----------

    [Fact]
    public async Task A_customer_lists_only_their_own_orders_newest_first_page_by_page()
    {
        var token = Token();
        var (older, _) = await CapturedOrder(customer: token);
        api.Clock.Advance(TimeSpan.FromSeconds(1)); // "newest first" needs two creation times (the test clock stands still)
        var newer = await ReadyOrder(token);
        (await CapturedOrder()).Order.ShouldNotBe(older); // another customer's order

        using var first = await Send(HttpMethod.Get, "/api/v1/orders?limit=1", token);
        var page = await Read(first);
        page.GetProperty("orders").EnumerateArray().Single().GetProperty("orderId").GetGuid().ShouldBe(newer);
        var cursor = page.GetProperty("nextCursor").GetString();
        using var second = await Send(HttpMethod.Get, $"/api/v1/orders?limit=1&cursor={cursor}", token);
        var last = await Read(second);
        var trip = last.GetProperty("orders").EnumerateArray().Single();
        trip.GetProperty("orderId").GetGuid().ShouldBe(older);
        // My trips shows the route and the dates, and splits upcoming from past by them: the list says what was booked.
        var flown = trip.GetProperty("items")[0].GetProperty("flight").GetProperty("legs")[0].GetProperty("segments")[0];
        (flown.GetProperty("origin").GetString(), flown.GetProperty("destination").GetString()).ShouldBe(("LHR", "JFK"));
        using var third = await Send(HttpMethod.Get, $"/api/v1/orders?limit=1&cursor={last.GetProperty("nextCursor").GetString()}", token);
        (await Read(third)).GetProperty("orders").GetArrayLength().ShouldBe(0);

        (await Send(HttpMethod.Get, "/api/v1/orders?cursor=not-a-cursor", token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Send(HttpMethod.Get, "/api/v1/orders?limit=51", token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_cancellation_request_is_recorded_once_acknowledged_and_completed_by_the_cancellation_case()
    {
        var token = Token();
        var (order, price) = await CapturedOrder(customer: token);
        var url = $"/api/v1/orders/{order}/cancellation-requests";
        var key = NewKey();

        using var requested = await Send(HttpMethod.Post, url, token, key: key);
        using var replay = await Send(HttpMethod.Post, url, token, key: key);
        using var again = await Send(HttpMethod.Post, url, token, key: NewKey());
        using var stranger = await Send(HttpMethod.Post, url, Token(), key: NewKey());

        requested.StatusCode.ShouldBe(HttpStatusCode.Created);
        var requestId = (await Read(requested)).GetProperty("requestId").GetGuid();
        replay.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Read(replay)).GetProperty("requestId").GetGuid().ShouldBe(requestId);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Read(again)).GetProperty("type").GetString().ShouldBe("cancellation-already-requested");
        stranger.StatusCode.ShouldBe(HttpStatusCode.NotFound); // never says another customer's order exists
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Fulfilled); // nothing is cancelled by asking

        using var open = await Send(HttpMethod.Get, "/api/admin/v1/cancellation-requests", Staff(TestStaffTokens.Operations));
        (await Read(open)).EnumerateArray().ShouldContain(r => r.GetProperty("requestId").GetGuid() == requestId);

        // Operations cancel the flight through its supplier (ADR 0037): the request is completed by that case once cancelled.
        var item = (await LoadOrder(order)).Items[0].Id;
        using var recorded = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations), new
        {
            kind = "Cancellation",
            itemIds = new[] { item },
            reason = "TICKET-701",
        }, NewKey());
        recorded.StatusCode.ShouldBe(HttpStatusCode.Created);

        using var mine = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", token);
        (await Read(mine)).GetProperty("cancellationRequest").GetProperty("status").GetString().ShouldBe("Completed");
        await Run("orders.outbox");
        await Run(SendNotificationsJob.Name);
        EmailsAbout(order).Single(m => m.Subject == "We have received your cancellation request").TextBody.ShouldNotContain(price.Currency.Value);
        EmailsAbout(order).ShouldContain(m => m.Subject == "Your booking has been cancelled");
    }

    [Fact]
    public async Task A_declined_request_tells_the_customer_support_will_call_and_a_withdrawn_one_is_closed()
    {
        var token = Token();
        var (order, _) = await CapturedOrder(customer: token);
        using var requested = await Send(HttpMethod.Post, $"/api/v1/orders/{order}/cancellation-requests", token, key: NewKey());
        var requestId = (await Read(requested)).GetProperty("requestId").GetGuid();

        using var declined = await Send(HttpMethod.Post, $"/api/admin/v1/cancellation-requests/{requestId}/decline", Staff(TestStaffTokens.Operations),
            new { reason = "TICKET-702 non-refundable fare" });
        using var twice = await Send(HttpMethod.Post, $"/api/admin/v1/cancellation-requests/{requestId}/decline", Staff(TestStaffTokens.Operations),
            new { reason = "TICKET-702" });
        using var withdrawLate = await Send(HttpMethod.Post, $"/api/v1/orders/{order}/cancellation-requests/{requestId}/withdrawal", token);

        declined.StatusCode.ShouldBe(HttpStatusCode.OK);
        twice.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using (var scope = api.Services.CreateScope())
        {
            var audit = await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<TravelBooking.BuildingBlocks.Audit.AuditEntry>().AsNoTracking()
                .SingleAsync(a => a.Action == CancellationRequestHandler.DeclineAction && a.Target == $"cancellation-request:{requestId}", Ct);
            (audit.Before, audit.After).ShouldBe(("Open", "Declined; TICKET-702 non-refundable fare"));
            audit.Actor.ShouldStartWith("staff:");
        }

        withdrawLate.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var mine = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", token);
        var seen = (await Read(mine)).GetProperty("cancellationRequest");
        seen.GetProperty("status").GetString().ShouldBe("Declined");
        seen.GetRawText().ShouldNotContain("TICKET-702"); // the staff note stays internal
        await Run("orders.outbox");
        await Run(SendNotificationsJob.Name);
        EmailsAbout(order).Single(m => m.Subject == "We could not cancel your booking").TextBody.ShouldNotContain("TICKET");

        // A new request after a decline is allowed, and its customer may withdraw it; nobody else can.
        using var second = await Send(HttpMethod.Post, $"/api/v1/orders/{order}/cancellation-requests", token, key: NewKey());
        var secondId = (await Read(second)).GetProperty("requestId").GetGuid();
        (await Send(HttpMethod.Post, $"/api/v1/orders/{order}/cancellation-requests/{secondId}/withdrawal", Token())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var (otherOrder, _) = await CapturedOrder(customer: token);
        (await Send(HttpMethod.Post, $"/api/v1/orders/{otherOrder}/cancellation-requests/{secondId}/withdrawal", token)).StatusCode
            .ShouldBe(HttpStatusCode.NotFound); // the request of another order of the same customer: nothing changes
        using (var still = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", token))
        {
            (await Read(still)).GetProperty("cancellationRequest").GetProperty("status").GetString().ShouldBe("Open");
        }

        using var withdrawn = await Send(HttpMethod.Post, $"/api/v1/orders/{order}/cancellation-requests/{secondId}/withdrawal", token);
        using var withdrawnAgain = await Send(HttpMethod.Post, $"/api/v1/orders/{order}/cancellation-requests/{secondId}/withdrawal", token);
        (await Read(withdrawn)).GetProperty("status").GetString().ShouldBe("Withdrawn");
        withdrawnAgain.StatusCode.ShouldBe(HttpStatusCode.OK); // a repeat answers the same
        (await Read(withdrawnAgain)).GetProperty("requestId").GetGuid().ShouldBe(secondId);
    }

    [Fact]
    public async Task A_parallel_withdrawal_and_decline_resolve_the_request_once_and_a_goodwill_refund_leaves_it_open()
    {
        var token = Token();
        var (order, _) = await CapturedOrder(customer: token);
        using var requested = await Send(HttpMethod.Post, $"/api/v1/orders/{order}/cancellation-requests", token, key: NewKey());
        var requestId = (await Read(requested)).GetProperty("requestId").GetGuid();

        // A goodwill refund is not a cancellation: the request stays open.
        using var goodwill = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Goodwill", amount = "5", reason = "TICKET-703" }, NewKey());
        goodwill.StatusCode.ShouldBe(HttpStatusCode.Created);
        using (var open = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", token))
        {
            (await Read(open)).GetProperty("cancellationRequest").GetProperty("status").GetString().ShouldBe("Open");
        }

        var withdraw = Send(HttpMethod.Post, $"/api/v1/orders/{order}/cancellation-requests/{requestId}/withdrawal", token);
        var decline = Send(HttpMethod.Post, $"/api/admin/v1/cancellation-requests/{requestId}/decline", Staff(TestStaffTokens.Operations),
            new { reason = "TICKET-704" });
        using var withdrawn = await withdraw;
        using var declined = await decline;

        new[] { withdrawn.StatusCode, declined.StatusCode }.Count(s => s == HttpStatusCode.OK).ShouldBe(1); // exactly one resolution
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        var stored = await db.Set<CancellationRequest>().AsNoTracking().SingleAsync(r => r.Id == requestId, Ct);
        stored.Status.ShouldBe(declined.StatusCode == HttpStatusCode.OK ? CancellationRequestStatus.Declined : CancellationRequestStatus.Withdrawn);
        (await db.Set<TravelBooking.BuildingBlocks.Audit.AuditEntry>().AsNoTracking()
            .CountAsync(a => a.Target == $"cancellation-request:{requestId}", Ct)).ShouldBe(declined.StatusCode == HttpStatusCode.OK ? 1 : 0);
    }

    [Fact]
    public async Task Only_a_confirmed_booking_can_be_asked_to_be_cancelled_and_parallel_requests_open_one()
    {
        var token = Token();
        var unpaid = await ReadyOrder(token);
        using var refused = await Send(HttpMethod.Post, $"/api/v1/orders/{unpaid}/cancellation-requests", token, key: NewKey());
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Read(refused)).GetProperty("type").GetString().ShouldBe("not-cancellable");
        (await Send(HttpMethod.Post, $"/api/v1/orders/{unpaid}/cancellation-requests", token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest); // no key

        var (order, _) = await CapturedOrder(customer: token);
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            Send(HttpMethod.Post, $"/api/v1/orders/{order}/cancellation-requests", token, key: NewKey())));
        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        responses.Where(r => r.StatusCode != HttpStatusCode.Created).ShouldAllBe(r => r.StatusCode == HttpStatusCode.Conflict);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    // ---------- Cancellations and refunds (ADR 0027) ----------

    [Fact]
    public async Task A_cancellation_is_refunded_once_after_a_second_person_approves_it_and_the_customer_is_told()
    {
        var (order, price) = await CapturedOrder();
        var item = (await LoadOrder(order)).Items[0].Id;

        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations), new
        {
            kind = "Cancellation",
            itemIds = new[] { item },
            reason = "TICKET-501",
        }, NewKey());
        opened.StatusCode.ShouldBe(HttpStatusCode.Created);
        var refundCase = await Read(opened);
        var caseId = refundCase.GetProperty("caseId").GetGuid();
        (refundCase.GetProperty("status").GetString(), refundCase.GetProperty("amount").GetProperty("amount").GetString())
            .ShouldBe(("PendingApproval", price.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture))); // computed by the server
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Cancelled); // voided at the supplier the same day: refunded in full
        await Run("orders.outbox");
        (await CountRefunds(order)).ShouldBe(0); // nothing refunded before approval

        using var byOpener = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/decision", Staff(TestStaffTokens.Operations), new { approve = true, reason = "TICKET-501" });
        byOpener.StatusCode.ShouldBe(HttpStatusCode.Forbidden); // Operations opens; it never approves
        using var approved = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/decision", Staff(TestStaffTokens.Finance), new { approve = true, reason = "TICKET-501 checked" });
        (await Read(approved)).GetProperty("status").GetString().ShouldBe("Approved");

        await Run("orders.outbox");
        await Run("orders.outbox");
        await Run(ExecuteRefundsJob.Name);
        await Run(ExecuteRefundsJob.Name);
        await Run("payments.outbox");
        await Run(SendNotificationsJob.Name);

        (await CountRefunds(order)).ShouldBe(1); // once
        using var cases = await Send(HttpMethod.Get, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations));
        (await Read(cases)).EnumerateArray().Single().GetProperty("status").GetString().ShouldBe("Refunded");
        var email = EmailsAbout(order).Single(m => m.Subject == "Your refund has been sent");
        email.TextBody.ShouldContain($"Refunded: {price.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)} {price.Currency.Value}");
        var cancelled = EmailsAbout(order).Single(m => m.Subject == "Your booking has been cancelled"); // once, when the cancellation was recorded
        cancelled.TextBody.ShouldContain("If a refund is due");
        cancelled.TextBody.ShouldNotContain(price.Currency.Value); // no amount promised before a second person approves it
    }

    [Fact]
    public async Task A_refund_that_failed_is_told_to_the_customer_as_delayed_never_as_sent()
    {
        var (order, price) = await CapturedOrder();
        var settled = new TravelBooking.Modules.Payments.Contracts.PaymentRefundSettled(Guid.NewGuid(), api.Clock.GetUtcNow(), order, Guid.NewGuid(), Guid.NewGuid(),
            new Money(10m, price.Currency), Succeeded: false, "trace-refund-failed");
        using (var scope = api.Services.CreateScope())
        {
            var handler = scope.ServiceProvider.GetServices<IIntegrationEventHandler<TravelBooking.Modules.Payments.Contracts.PaymentRefundSettled>>()
                .Single(h => h is TravelBooking.Modules.Notifications.Application.PaymentRefundSettledHandler);
            await handler.HandleAsync(settled, Ct);
            await handler.HandleAsync(settled, Ct); // delivered twice: one notice
        }

        await Run(SendNotificationsJob.Name);

        EmailsAbout(order).ShouldNotContain(m => m.Subject == "Your refund has been sent");
        var delayed = EmailsAbout(order).Single(m => m.Subject == "Your refund is delayed").TextBody;
        delayed.ShouldContain($"Refund amount: 10 {price.Currency.Value}");
        delayed.ShouldNotContain("Refunded:");
    }

    [Fact]
    public async Task A_refund_in_review_is_checked_with_the_provider_in_parallel_safely_and_never_sent_again()
    {
        var (order, _) = await CapturedOrder(MockPaymentMethods.RefundPending);
        var refundId = await ApprovedGoodwill(order, "10");
        await Run(ExecuteRefundsJob.Name); // sent once: pending at the provider
        api.Clock.Advance(RefundRecord.UnresolvedAfter);
        await Run(ExecuteRefundsJob.Name); // still pending after its limit: a person decides
        (await RefundOf(refundId)).Status.ShouldBe(RefundRecordStatus.ManualReview);

        var url = $"/api/admin/v1/payments/refunds/{refundId}/review-resolutions";
        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            Send(HttpMethod.Post, url, Staff(TestStaffTokens.Operations), new { reason = "TICKET-601" })));
        foreach (var response in responses)
        {
            using (response)
            {
                response.StatusCode.ShouldBe(HttpStatusCode.OK);
                var body = await Read(response);
                (body.GetProperty("resolved").GetBoolean(), body.GetProperty("status").GetString()).ShouldBe((false, "ManualReview"));
            }
        }

        using var missing = await Send(HttpMethod.Post, $"/api/admin/v1/payments/refunds/{Guid.NewGuid()}/review-resolutions",
            Staff(TestStaffTokens.Operations), new { reason = "TICKET-601" });
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await RefundOf(refundId)).Status.ShouldBe(RefundRecordStatus.ManualReview); // the provider still says pending
        (await CountRefunds(order)).ShouldBe(1);
    }

    [Fact]
    public async Task A_refund_that_is_not_in_review_says_where_it_stands()
    {
        var (order, _) = await CapturedOrder();
        var refundId = await ApprovedGoodwill(order, "10");
        await Run(ExecuteRefundsJob.Name);

        using var settled = await Send(HttpMethod.Post, $"/api/admin/v1/payments/refunds/{refundId}/review-resolutions",
            Staff(TestStaffTokens.Operations), new { reason = "TICKET-602" });

        settled.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await Read(settled);
        (problem.GetProperty("type").GetString(), problem.GetProperty("refundStatus").GetString()).ShouldBe(("not-in-review", "Succeeded"));
    }

    // A goodwill case opened by Operations and approved by Finance, delivered to Payments: its id is the refund's.
    private async Task<Guid> ApprovedGoodwill(Guid order, string amount)
    {
        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Goodwill", amount, reason = "TICKET-600" }, NewKey());
        var caseId = (await Read(opened)).GetProperty("caseId").GetGuid();
        using var approved = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/decision", Staff(TestStaffTokens.Finance),
            new { approve = true, reason = "TICKET-600 checked" });
        approved.StatusCode.ShouldBe(HttpStatusCode.OK);
        await Run("orders.outbox");
        return caseId;
    }

    private async Task<RefundRecord> RefundOf(Guid refundId)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Set<RefundRecord>().AsNoTracking().SingleAsync(r => r.Id == refundId, Ct);
    }

    [Fact]
    public async Task A_goodwill_refund_never_exceeds_what_can_be_refunded_and_its_opener_cannot_approve_it()
    {
        var (order, price) = await CapturedOrder();
        var url = $"/api/admin/v1/orders/{order}/refund-cases";

        using var tooMuch = await Send(HttpMethod.Post, url, Staff(TestStaffTokens.Administrator),
            new { kind = "Goodwill", amount = (price.Amount + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), reason = "TICKET-502" }, NewKey());
        using var goodwill = await Send(HttpMethod.Post, url, Staff(TestStaffTokens.Administrator), new { kind = "Goodwill", amount = "10", reason = "TICKET-502" }, NewKey());
        var caseId = (await Read(goodwill)).GetProperty("caseId").GetGuid();
        using var self = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/decision", Staff(TestStaffTokens.Administrator), new { approve = true, reason = "TICKET-502" });
        using var otherWithdraws = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/withdrawal", Staff(TestStaffTokens.Operations), new { reason = "TICKET-502" });

        (await Problem(tooMuch)).ShouldBe((HttpStatusCode.Conflict, "exceeds-refundable"));
        (await Problem(self)).ShouldBe((HttpStatusCode.Forbidden, "self-approval-not-allowed"));
        (await Problem(otherWithdraws)).ShouldBe((HttpStatusCode.Forbidden, "withdrawal-requester-only"));
    }

    [Fact]
    public async Task Nothing_is_refunded_for_an_order_that_was_never_charged()
    {
        var order = await ReadyOrder(Token());

        using var refused = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Goodwill", amount = "10", reason = "TICKET-503" }, NewKey());

        (await Problem(refused)).ShouldBe((HttpStatusCode.Conflict, "not-captured"));
    }

    // Idempotency (non-negotiable 4): one case per requester and key, also for requests sent at the same moment; the
    // same key for another request is refused. Without a key nothing is opened.
    [Fact]
    public async Task A_repeated_refund_request_opens_one_case_and_a_reused_key_is_refused()
    {
        var (order, _) = await CapturedOrder();
        var url = $"/api/admin/v1/orders/{order}/refund-cases";
        var key = NewKey();
        var goodwill = new { kind = "Goodwill", amount = "10", reason = "TICKET-504" };

        var parallel = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Send(HttpMethod.Post, url, Staff(TestStaffTokens.Operations), goodwill, key)));
        using var replay = await Send(HttpMethod.Post, url, Staff(TestStaffTokens.Operations), goodwill, key);
        using var reused = await Send(HttpMethod.Post, url, Staff(TestStaffTokens.Operations), new { kind = "Goodwill", amount = "11", reason = "TICKET-504" }, key);
        using var withoutKey = await Send(HttpMethod.Post, url, Staff(TestStaffTokens.Operations), goodwill);

        parallel.Select(r => r.StatusCode).ShouldAllBe(code => code == HttpStatusCode.Created || code == HttpStatusCode.OK);
        replay.StatusCode.ShouldBe(HttpStatusCode.OK);
        parallel.Select(r => Read(r).Result.GetProperty("caseId").GetGuid()).Distinct().ShouldHaveSingleItem()
            .ShouldBe((await Read(replay)).GetProperty("caseId").GetGuid());
        (await Problem(reused)).ShouldBe((HttpStatusCode.Conflict, "idempotency-conflict"));
        withoutKey.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        foreach (var response in parallel)
        {
            response.Dispose();
        }
    }

    // Concurrency (testing rules): approvals at the same moment request one refund; refunds that together exceed the
    // charge never refund more than it; one item cancelled twice at once is one case.
    [Fact]
    public async Task Parallel_approvals_refund_once_and_parallel_refunds_never_exceed_the_charge()
    {
        var (order, price) = await CapturedOrder();
        var url = $"/api/admin/v1/orders/{order}/refund-cases";
        var share = decimal.Round(price.Amount * 0.6m, 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var opened = await Task.WhenAll(
            Send(HttpMethod.Post, url, Staff(TestStaffTokens.Operations), new { kind = "Goodwill", amount = share, reason = "TICKET-505" }, NewKey()),
            Send(HttpMethod.Post, url, Staff(TestStaffTokens.Operations), new { kind = "Goodwill", amount = share, reason = "TICKET-505" }, NewKey()));
        var caseIds = opened.Where(r => r.StatusCode == HttpStatusCode.Created).Select(r => Read(r).Result.GetProperty("caseId").GetGuid()).ToList();
        caseIds.ShouldNotBeEmpty();

        foreach (var caseId in caseIds)
        {
            var decisions = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
                Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/decision", Staff(TestStaffTokens.Finance), new { approve = true, reason = "TICKET-505" })));
            decisions.Count(d => d.StatusCode == HttpStatusCode.OK).ShouldBe(1); // the others: already decided, or a conflict
        }

        await Run("orders.outbox");
        await Run(ExecuteRefundsJob.Name);
        await Run("payments.outbox");
        await Run("orders.outbox");

        (await CountOutbox(order, "OrderRefundRequested")).ShouldBe(caseIds.Count); // one per approved case
        using var scope = api.Services.CreateScope();
        var refunds = await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Set<RefundRecord>().AsNoTracking()
            .Where(r => r.OrderId == order).ToListAsync(Ct);
        refunds.Count.ShouldBe(caseIds.Count);
        refunds.Where(r => r.Status != RefundRecordStatus.Failed).Sum(r => r.AmountValue).ShouldBeLessThanOrEqualTo(price.Amount);
        foreach (var response in opened)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task One_item_cancelled_twice_at_once_opens_one_case()
    {
        var (order, price) = await CapturedOrder();
        var item = (await LoadOrder(order)).Items[0].Id;
        var cancel = new
        {
            kind = "Cancellation",
            itemIds = new[] { item },
            reason = "TICKET-506",
        };

        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations), cancel, NewKey())));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        using var cases = await Send(HttpMethod.Get, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations));
        (await Read(cases)).GetArrayLength().ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    // QA BUG-004: staff find any booking by its supplier reference (whatever its case) or our order id; nothing for others.
    [Fact]
    public async Task Staff_find_a_booking_by_its_reference_or_order_id_and_nobody_else_can_search()
    {
        var customer = Token();
        var (order, _) = await CapturedOrder(customer: customer);
        var reference = (await LoadOrder(order)).Items[0].SupplierLocator!;

        using var byReference = await Send(HttpMethod.Get, $"/api/admin/v1/orders/search?q={reference.ToLowerInvariant()}", Staff(TestStaffTokens.Operations));
        using var byId = await Send(HttpMethod.Get, $"/api/admin/v1/orders/search?q={order}", Staff(TestStaffTokens.Operations));
        using var none = await Send(HttpMethod.Get, "/api/admin/v1/orders/search?q=NO-SUCH-REF", Staff(TestStaffTokens.Operations));
        using var malformed = await Send(HttpMethod.Get, "/api/admin/v1/orders/search?q=a%27%20or%201%3D1", Staff(TestStaffTokens.Operations));
        using var asCustomer = await Send(HttpMethod.Get, $"/api/admin/v1/orders/search?q={reference}", customer);
        using var withoutPermission = await Send(HttpMethod.Get, $"/api/admin/v1/orders/search?q={reference}", Staff(TestStaffTokens.Unassigned));
        using var anonymous = await api.CreateClient().GetAsync($"/api/admin/v1/orders/search?q={reference}", Ct);

        (await Read(byReference)).GetProperty("orders").EnumerateArray().Single().GetProperty("orderId").GetGuid().ShouldBe(order);
        (await Read(byId)).GetProperty("orders").EnumerateArray().Single().GetProperty("orderId").GetGuid().ShouldBe(order);
        (await Read(none)).GetProperty("orders").GetArrayLength().ShouldBe(0);
        malformed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        asCustomer.StatusCode.ShouldBeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden); // a customer is not staff
        withoutPermission.StatusCode.ShouldBe(HttpStatusCode.Forbidden); // staff, but without orders.read
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------- Staff flight cancellation at the supplier (ADR 0037) ----------

    [Fact]
    public async Task F41_staff_see_the_suppliers_quote_then_a_later_cancellation_refunds_what_it_states()
    {
        var (order, price) = await CapturedOrder(fare: "Flexi");
        var item = (await LoadOrder(order)).Items[0].Id;
        api.Clock.Advance(TimeSpan.FromDays(1)); // past the issue day: refunded less the fare's penalty, no longer voided
        var expected = Math.Round(price.Amount * 0.8m /* the mock's Flexi fare keeps 20% after the issue day (ADR 0037, test data) */, 3).ToString(System.Globalization.CultureInfo.InvariantCulture);

        using var quote = await Send(HttpMethod.Get, $"/api/admin/v1/orders/{order}/refund-quote?itemId={item}", Staff(TestStaffTokens.Operations));
        var quoted = await Read(quote);
        (quoted.GetProperty("kind").GetString(), quoted.GetProperty("refund").GetProperty("amount").GetString(), quoted.GetProperty("neverCharged").GetBoolean())
            .ShouldBe(("TicketsRefunded", expected, false));
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Fulfilled); // a quote changes nothing

        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Cancellation", itemIds = new[] { item }, reason = "TICKET-901" }, NewKey());

        opened.StatusCode.ShouldBe(HttpStatusCode.Created);
        var refundCase = await Read(opened);
        (refundCase.GetProperty("status").GetString(), decimal.Parse(refundCase.GetProperty("amount").GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture))
            .ShouldBe(("PendingApproval", decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture)));
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Cancelled);
    }

    [Fact]
    public async Task Only_staff_who_open_refunds_can_ask_for_a_quote_or_record_a_suppliers_refund()
    {
        var customer = Token();
        var (order, _) = await CapturedOrder(customer: customer);
        var item = (await LoadOrder(order)).Items[0].Id;
        var url = $"/api/admin/v1/orders/{order}/refund-quote?itemId={item}";
        var statement = new { supplierRefund = "10", supplierReference = "STMT-1", reason = "TICKET-902" };

        using var asCustomer = await Send(HttpMethod.Get, url, customer);
        using var unassigned = await Send(HttpMethod.Get, url, Staff(TestStaffTokens.Unassigned));
        using var anonymous = await api.CreateClient().GetAsync(url, Ct);
        using var unknownItem = await Send(HttpMethod.Get, $"/api/admin/v1/orders/{order}/refund-quote?itemId={Guid.NewGuid()}", Staff(TestStaffTokens.Operations));
        using var stateAsCustomer = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{Guid.NewGuid()}/supplier-refund", customer, statement, NewKey());
        using var stateUnassigned = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{Guid.NewGuid()}/supplier-refund", Staff(TestStaffTokens.Unassigned), statement, NewKey());
        using var typed = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations), new
        {
            kind = "Cancellation",
            itemIds = new[] { item },
            supplierReference = "DESK-1",
            supplierRefund = "1",
            reason = "TICKET-902",
        }, NewKey());

        asCustomer.StatusCode.ShouldBeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        unassigned.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        unknownItem.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        stateAsCustomer.StatusCode.ShouldBeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        stateUnassigned.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        typed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Read(typed)).GetProperty("type").GetString().ShouldBe("supplier-refund-not-accepted"); // a flight's refund comes from its supplier
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Fulfilled);
    }

    [Fact]
    public async Task F42_a_cancellation_whose_answer_was_lost_is_accepted_then_settled_by_a_lookup_never_sent_again()
    {
        var (order, price) = await CapturedOrder(surname: MockBookingScenarios.CancelTimeoutFamilyName);
        var item = (await LoadOrder(order)).Items[0].Id;
        var cancel = new { kind = "Cancellation", itemIds = new[] { item }, reason = "TICKET-903" };
        var key = NewKey();

        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations), cancel, key);
        using var replay = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations), cancel, key);

        opened.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var caseId = (await Read(opened)).GetProperty("caseId").GetGuid();
        replay.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await Read(replay)).GetProperty("caseId").GetGuid().ShouldBe(caseId);
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.CancellationPending);
        using var decided = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/decision", Staff(TestStaffTokens.Finance), new { approve = true, reason = "TICKET-903" });
        decided.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Read(decided)).GetProperty("type").GetString().ShouldBe("refund-awaiting-supplier");

        await Run(WatchTicketingJob.Name); // before its lookup time: nothing
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.CancellationPending);
        api.Clock.Advance(TimeSpan.FromMinutes(6));
        await Run(WatchTicketingJob.Name);

        var stored = await LoadOrder(order);
        stored.Items[0].Status.ShouldBe(OrderItemStatus.Cancelled);
        stored.Timeline.Count(e => e.ToStatus == nameof(OrderItemStatus.CancellationPending) && e.FromStatus != e.ToStatus).ShouldBe(1); // sent once
        stored.Timeline.ShouldNotContain(e => e.Reason.Contains("sent again", StringComparison.Ordinal)); // the lookup found it cancelled
        using var cases = await Send(HttpMethod.Get, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations));
        var settled = (await Read(cases)).EnumerateArray().Single();
        (settled.GetProperty("status").GetString(), settled.GetProperty("amount").GetProperty("amount").GetString())
            .ShouldBe(("PendingApproval", price.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task F46_a_refused_cancellation_leaves_the_booking_standing_and_the_desk_record_then_cancels_it()
    {
        var (order, price) = await CapturedOrder(surname: MockBookingScenarios.CancelRefusedFamilyName);
        var item = (await LoadOrder(order)).Items[0].Id;

        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Cancellation", itemIds = new[] { item }, reason = "TICKET-904" }, NewKey());

        opened.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await Read(opened)).GetProperty("status").GetString().ShouldBe("Rejected");
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Fulfilled);

        using var desk = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations), new
        {
            kind = "Cancellation",
            itemIds = new[] { item },
            supplierReference = "DESK-CXL-904",
            supplierRefund = price.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            reason = "TICKET-904 desk",
        }, NewKey());

        desk.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await Read(desk)).GetProperty("status").GetString().ShouldBe("PendingApproval");
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Cancelled);
    }

    [Fact]
    public async Task F47_a_refund_the_supplier_did_not_state_is_recorded_by_one_person_and_approved_by_another()
    {
        var (order, price) = await CapturedOrder(surname: MockBookingScenarios.CancelRefundUnstatedFamilyName);
        var item = (await LoadOrder(order)).Items[0].Id;

        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Cancellation", itemIds = new[] { item }, reason = "TICKET-905" }, NewKey());

        opened.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var caseId = (await Read(opened)).GetProperty("caseId").GetGuid();
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Cancelled); // cancelled; only its refund is awaited

        var url = $"/api/admin/v1/refund-cases/{caseId}/supplier-refund";
        var key = NewKey();
        using var stated = await Send(HttpMethod.Post, url, Staff(TestStaffTokens.Operations), new { supplierRefund = "200", supplierReference = "STMT-905", reason = "TICKET-905" }, key);
        using var replay = await Send(HttpMethod.Post, url, Staff(TestStaffTokens.Operations), new { supplierRefund = "200", supplierReference = "STMT-905", reason = "TICKET-905" }, key);
        using var other = await Send(HttpMethod.Post, url, Staff(TestStaffTokens.Operations), new { supplierRefund = "250", supplierReference = "STMT-905", reason = "TICKET-905" }, key);
        using var again = await Send(HttpMethod.Post, url, Staff(TestStaffTokens.Operations), new { supplierRefund = "250", supplierReference = "STMT-905", reason = "TICKET-905" }, NewKey());

        stated.StatusCode.ShouldBe(HttpStatusCode.OK);
        var ready = await Read(stated);
        (ready.GetProperty("status").GetString(), ready.GetProperty("amount").GetProperty("amount").GetString())
            .ShouldBe(("PendingApproval", Math.Min(200m, price.Amount).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        replay.StatusCode.ShouldBe(HttpStatusCode.OK);
        other.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Read(other)).GetProperty("type").GetString().ShouldBe("idempotency-conflict");
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Read(again)).GetProperty("type").GetString().ShouldBe("refund-not-awaiting-statement");
        using var approved = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/decision", Staff(TestStaffTokens.Finance), new { approve = true, reason = "TICKET-905 checked" });
        approved.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Whoever_records_the_suppliers_refund_can_neither_approve_nor_withdraw_a_case_someone_else_opened()
    {
        var (order, _) = await CapturedOrder(surname: MockBookingScenarios.CancelRefundUnstatedFamilyName);
        var item = (await LoadOrder(order)).Items[0].Id;
        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Cancellation", itemIds = new[] { item }, reason = "TICKET-907" }, NewKey());
        var caseId = (await Read(opened)).GetProperty("caseId").GetGuid();
        using var stated = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/supplier-refund", Staff(TestStaffTokens.Administrator),
            new { supplierRefund = "200", supplierReference = "STMT-907", reason = "TICKET-907" }, NewKey());
        stated.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var selfApproved = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/decision", Staff(TestStaffTokens.Administrator),
            new { approve = true, reason = "TICKET-907" });
        using var withdrawn = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/withdrawal", Staff(TestStaffTokens.Administrator),
            new { reason = "TICKET-907" });
        using var approved = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/decision", Staff(TestStaffTokens.Finance),
            new { approve = true, reason = "TICKET-907 checked" });

        selfApproved.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Read(selfApproved)).GetProperty("type").GetString().ShouldBe("self-approval-not-allowed");
        withdrawn.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Read(withdrawn)).GetProperty("type").GetString().ShouldBe("withdrawal-requester-only");
        approved.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task F48_a_flight_cancelled_before_its_tickets_is_never_charged_and_its_hold_is_released()
    {
        var token = Token();
        var order = await ReadyOrder(token, MockBookingScenarios.TimeoutBookedFamilyName);
        (await Checkout(token, order, NewKey())).Dispose();
        await Run(ReconcileBookingsJob.Name);
        var item = (await LoadOrder(order)).Items[0];
        item.AwaitsTickets.ShouldBeTrue();

        using var quote = await Send(HttpMethod.Get, $"/api/admin/v1/orders/{order}/refund-quote?itemId={item.Id}", Staff(TestStaffTokens.Operations));
        (await Read(quote)).GetProperty("neverCharged").GetBoolean().ShouldBeTrue();
        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Cancellation", itemIds = new[] { item.Id }, reason = "TICKET-906" }, NewKey());

        opened.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await Read(opened)).GetProperty("status").GetString().ShouldBe("NoRefund");
        api.Clock.Advance(TimeSpan.FromMinutes(6));
        await Run(WatchTicketingJob.Name); // never ticketed afterwards
        await Run("orders.outbox");
        await Run(ReconcilePaymentAttemptsJob.Name);

        var stored = await LoadOrder(order);
        stored.Items[0].Status.ShouldBe(OrderItemStatus.Cancelled);
        stored.Timeline.Count(e => e.ToStatus == nameof(OrderItemStatus.Ticketing)).ShouldBe(0);
        var payment = await PaymentOf(order);
        (payment.Status, payment.CaptureRequestedAt).ShouldBe((PaymentAttemptStatus.Voided, null));
        (await CountOutbox(order, "OrderBookingSettled")).ShouldBe(0); // told it was cancelled, never that nothing was booked
    }

    // ---------- The customer's trip: tickets, refunds and the cancellation quote (CUS-16, CUS-18, CUS-19) ----------

    [Fact]
    public async Task Order_shows_ticket_numbers_after_ticketing_and_the_confirmation_lists_them()
    {
        var token = Token();
        var (order, _) = await CapturedOrder(customer: token);
        await Run("orders.outbox");
        await Run(SendNotificationsJob.Name);

        var tickets = (await LoadOrder(order)).Items[0].IssuedTicketNumbers;
        tickets.ShouldNotBeEmpty();
        using var page = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", token);
        var body = await Read(page);
        body.GetProperty("items")[0].GetProperty("ticketNumbers").EnumerateArray().Select(t => t.GetString()).ShouldBe(tickets);
        body.GetProperty("refunds").GetArrayLength().ShouldBe(0);
        var email = EmailsAbout(order).ShouldHaveSingleItem();
        email.TextBody.ShouldContain($"E-ticket numbers: {string.Join(", ", tickets)}");
        email.TextBody.ShouldContain("Flight: ");
        email.TextBody.ShouldContain(" LHR to JFK, ");
        (await NoticeFor(order)).TemplateVersion.ShouldBe(NoticeTemplates.Version);
    }

    [Fact]
    public async Task F68_order_refunds_show_customer_status_only()
    {
        var token = Token();
        var (order, price) = await CapturedOrder(customer: token);
        var item = (await LoadOrder(order)).Items[0].Id;
        using var opened = await Send(HttpMethod.Post, $"/api/admin/v1/orders/{order}/refund-cases", Staff(TestStaffTokens.Operations),
            new { kind = "Cancellation", itemIds = new[] { item }, reason = "TICKET-681" }, NewKey());
        var caseId = (await Read(opened)).GetProperty("caseId").GetGuid();

        using var before = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", token);
        var pending = (await Read(before)).GetProperty("refunds").EnumerateArray().Single();
        (pending.GetProperty("refundId").GetGuid(), pending.GetProperty("status").GetString(), pending.GetProperty("amount").ValueKind)
            .ShouldBe((caseId, "Processing", JsonValueKind.Null)); // no amount before a second person approves it
        pending.GetProperty("itemIds").EnumerateArray().Single().GetGuid().ShouldBe(item);

        using var approved = await Send(HttpMethod.Post, $"/api/admin/v1/refund-cases/{caseId}/decision", Staff(TestStaffTokens.Finance), new { approve = true, reason = "TICKET-681 checked" });
        approved.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var after = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", token);
        var text = await after.Content.ReadAsStringAsync(Ct);
        var body = JsonDocument.Parse(text).RootElement;
        var refund = body.GetProperty("refunds").EnumerateArray().Single();
        (refund.GetProperty("status").GetString(), decimal.Parse(refund.GetProperty("amount").GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture))
            .ShouldBe(("Processing", price.Amount));
        body.GetProperty("items")[0].GetProperty("ticketNumbers").GetArrayLength().ShouldBe(0); // cancelled: no tickets to travel on
        text.ShouldNotContain("TICKET-681"); // never the staff reasons
        text.ShouldNotContain("decisionReason");
        text.ShouldNotContain("requestedBy");
    }

    [Fact]
    public async Task F41_customer_quote_for_a_ticketed_flight_matches_the_staff_quote_less_internal_fields()
    {
        var token = Token();
        var (order, _) = await CapturedOrder(customer: token, fare: "Flexi");
        var item = (await LoadOrder(order)).Items[0].Id;
        api.Clock.Advance(TimeSpan.FromDays(1)); // past the issue day: refunded less the fare's penalty

        using var staff = await Send(HttpMethod.Get, $"/api/admin/v1/orders/{order}/refund-quote?itemId={item}", Staff(TestStaffTokens.Operations));
        using var customer = await Send(HttpMethod.Get, $"/api/v1/orders/{order}/cancellation-quote", token);

        customer.StatusCode.ShouldBe(HttpStatusCode.OK);
        var text = await customer.Content.ReadAsStringAsync(Ct);
        var quote = JsonDocument.Parse(text).RootElement;
        var quoted = quote.GetProperty("items").EnumerateArray().Single();
        static decimal Amount(JsonElement amount) => decimal.Parse(amount.GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        var staffRefund = Amount((await Read(staff)).GetProperty("refund"));
        (quoted.GetProperty("itemId").GetGuid(), quoted.GetProperty("basis").GetString(), Amount(quoted.GetProperty("refund")))
            .ShouldBe((item, "SupplierQuote", staffRefund));
        Amount(quote.GetProperty("totalRefund")).ShouldBe(staffRefund);
        text.ShouldNotContain("supplierRefund");
        text.ShouldNotContain("TicketsRefunded"); // the supplier's kind
        text.ShouldNotContain("neverCharged");
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Fulfilled); // a quote changes nothing
    }

    [Fact]
    public async Task F60_quote_and_order_refunds_of_another_customer_are_404_and_an_unpaid_order_is_not_cancellable()
    {
        var owner = Token();
        var (order, _) = await CapturedOrder(customer: owner);
        var unpaid = await ReadyOrder(owner);
        var other = Token();

        using var quote = await Send(HttpMethod.Get, $"/api/v1/orders/{order}/cancellation-quote", other);
        using var page = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", other);
        using var notCancellable = await Send(HttpMethod.Get, $"/api/v1/orders/{unpaid}/cancellation-quote", owner);

        (await Problem(quote)).ShouldBe((HttpStatusCode.NotFound, "order-not-found"));
        page.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Problem(notCancellable)).ShouldBe((HttpStatusCode.Conflict, "not-cancellable"));
    }

    [Fact]
    public async Task Quote_supplier_unavailable_is_503()
    {
        var token = Token();
        var (order, _) = await CapturedOrder(customer: token);
        using var host = api.WithWebHostBuilder(b => b.UseSetting("Integrations:Flights:Mock:Scenario", "Unavailable"));
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/orders/{order}/cancellation-quote");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await client.SendAsync(request, Ct);

        (await Problem(response)).ShouldBe((HttpStatusCode.ServiceUnavailable, "try-again"));
    }

    private async Task<(Guid Order, Money Price)> CapturedOrder(string paymentMethod = MockPaymentMethods.Approved, string? customer = null, string surname = "Lovelace", string fare = "Saver")
    {
        var token = customer ?? Token();
        var order = await ReadyOrder(token, surname, email: $"booker-{Guid.NewGuid():N}@example.com", fare);
        (await Checkout(token, order, NewKey(), paymentMethod)).Dispose();
        await Run("orders.outbox");
        await Run(ReconcilePaymentAttemptsJob.Name);
        (await PaymentOf(order)).Status.ShouldBe(PaymentAttemptStatus.Captured);
        return (order, (await LoadOrder(order)).Items[0].AgreedPrice);
    }

    private static string Staff(string objectId) => TestStaffTokens.For(objectId);

    private async Task<int> CountRefunds(Guid orderId)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Set<RefundRecord>().CountAsync(r => r.OrderId == orderId, Ct);
    }

    [Fact]
    public async Task A_supplier_refusal_charges_nothing_and_releases_the_hold()
    {
        var token = Token();
        var order = await ReadyOrder(token, MockBookingScenarios.RejectedFamilyName);

        using var checkout = await Checkout(token, order, NewKey());

        var body = await Read(checkout);
        (body.GetProperty("outcome").GetString(), body.GetProperty("payment").GetString()).ShouldBe(("BookingFailed", "Released"));
        await Run("orders.outbox");
        await Run(ReconcilePaymentAttemptsJob.Name);
        var payment = await PaymentOf(order);
        payment.Status.ShouldBe(PaymentAttemptStatus.Voided);
        payment.CaptureRequestedAt.ShouldBeNull();
    }

    [Fact]
    public async Task F11_a_booking_that_timed_out_but_was_made_is_found_by_reconciliation_then_charged_never_booked_again()
    {
        var token = Token();
        var order = await ReadyOrder(token, MockBookingScenarios.TimeoutBookedFamilyName);

        using var checkout = await Checkout(token, order, NewKey());

        checkout.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await Read(checkout)).GetProperty("outcome").GetString().ShouldBe("BookingPending");
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.PendingConfirmation);
        (await CountOutbox(order, "OrderPaymentCaptureRequested")).ShouldBe(0); // never charged on an unknown booking

        await Run(ReconcileBookingsJob.Name);
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Confirmed); // booked, its tickets not yet issued
        (await CountOutbox(order, "OrderPaymentCaptureRequested")).ShouldBe(0); // ADR 0036: never charged before its tickets

        api.Clock.Advance(TimeSpan.FromMinutes(5)); // the Worker issues them once checkout is well past
        await Run(WatchTicketingJob.Name);
        await Run("orders.outbox");
        await Run(ReconcilePaymentAttemptsJob.Name);

        var stored = await LoadOrder(order);
        stored.Status.ShouldBe(OrderStatus.Confirmed);
        stored.Items[0].Status.ShouldBe(OrderItemStatus.Fulfilled);
        stored.Timeline.Count(e => e.ToStatus == "Booking").ShouldBe(1);
        stored.Timeline.Count(e => e.ToStatus == "Ticketing").ShouldBe(1);
        (await PaymentOf(order)).Status.ShouldBe(PaymentAttemptStatus.Captured);
    }

    // ---------- Ticketing (ADR 0036) ----------

    [Fact]
    public async Task F16_tickets_the_supplier_refuses_charge_nothing_cancel_the_booking_then_release_the_hold()
    {
        var token = Token();
        var order = await ReadyOrder(token, MockBookingScenarios.TicketingRejectedFamilyName);

        using var checkout = await Checkout(token, order, NewKey());

        // The booking still stands at the supplier: the hold waits until it is cancelled there.
        checkout.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await Read(checkout)).GetProperty("order").GetProperty("items")[0].GetProperty("status").GetString().ShouldBe("PendingConfirmation");
        await Run("orders.outbox");
        (await CountOutbox(order, "OrderPaymentReleaseRequested")).ShouldBe(0);

        await Run(WatchTicketingJob.Name); // the unticketed booking is cancelled at the supplier
        await Run("orders.outbox");
        await Run(ReconcilePaymentAttemptsJob.Name);

        var stored = await LoadOrder(order);
        (stored.Items[0].Status, stored.Status).ShouldBe((OrderItemStatus.FulfilmentFailed, OrderStatus.Failed));
        stored.Items[0].SupplierCancelOutcome.ShouldBe(SupplierCancelOutcome.Cancelled);
        (await CountOutbox(order, "OrderPaymentCaptureRequested")).ShouldBe(0);
        (await PaymentOf(order)).Status.ShouldBe(PaymentAttemptStatus.Voided);
    }

    [Fact]
    public async Task F18_tickets_issued_behind_a_timeout_are_found_by_lookup_then_charged_never_requested_again()
    {
        var token = Token();
        var order = await ReadyOrder(token, MockBookingScenarios.TicketingTimeoutIssuedFamilyName);

        using var checkout = await Checkout(token, order, NewKey());

        checkout.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await Read(checkout)).GetProperty("order").GetProperty("items")[0].GetProperty("status").GetString().ShouldBe("PendingConfirmation");
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Ticketing);

        await Run(WatchTicketingJob.Name); // inside the lookup window: nothing
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Ticketing);

        api.Clock.Advance(TimeSpan.FromMinutes(6));
        await Run(WatchTicketingJob.Name);
        await Run("orders.outbox");
        await Run(ReconcilePaymentAttemptsJob.Name);

        var stored = await LoadOrder(order);
        stored.Items[0].Status.ShouldBe(OrderItemStatus.Fulfilled);
        stored.Timeline.Count(e => e is { FromStatus: "Confirmed", ToStatus: "Ticketing" }).ShouldBe(1); // asked for once
        (await CountOutbox(order, "OrderPaymentCaptureRequested")).ShouldBe(1);
        (await PaymentOf(order)).Status.ShouldBe(PaymentAttemptStatus.Captured);
    }

    [Fact]
    public async Task F19_tickets_not_issued_behind_a_timeout_fail_only_after_the_window_then_the_hold_is_released()
    {
        var token = Token();
        var order = await ReadyOrder(token, MockBookingScenarios.TicketingTimeoutNotIssuedFamilyName);
        using var checkout = await Checkout(token, order, NewKey());
        checkout.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        api.Clock.Advance(TimeSpan.FromMinutes(6));
        await Run(WatchTicketingJob.Name);
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.Ticketing); // still unticketed proves nothing yet

        api.Clock.Advance(TimeSpan.FromMinutes(10));
        await Run(WatchTicketingJob.Name);
        await Run("orders.outbox");
        await Run(ReconcilePaymentAttemptsJob.Name);

        var stored = await LoadOrder(order);
        stored.Items[0].Status.ShouldBe(OrderItemStatus.FulfilmentFailed);
        stored.Items[0].SupplierCancelOutcome.ShouldBe(SupplierCancelOutcome.Cancelled);
        (await PaymentOf(order)).Status.ShouldBe(PaymentAttemptStatus.Voided);
    }

    [Fact]
    public async Task Parallel_ticketing_lookups_fulfil_once_and_charge_once()
    {
        var token = Token();
        var order = await ReadyOrder(token, MockBookingScenarios.TicketingTimeoutIssuedFamilyName);
        using var checkout = await Checkout(token, order, NewKey());
        checkout.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        api.Clock.Advance(TimeSpan.FromMinutes(6));
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Run(WatchTicketingJob.Name)));

        var stored = await LoadOrder(order);
        stored.Items[0].Status.ShouldBe(OrderItemStatus.Fulfilled);
        stored.Timeline.Count(e => e is { FromStatus: "Ticketing", ToStatus: "Fulfilled" }).ShouldBe(1); // fulfilled once
        (await CountOutbox(order, "OrderPaymentCaptureRequested")).ShouldBe(1);
    }

    [Fact]
    public async Task Parallel_compensation_passes_send_one_supplier_cancellation_and_release_once()
    {
        var token = Token();
        var order = await ReadyOrder(token, MockBookingScenarios.TicketingRejectedFamilyName);
        using var checkout = await Checkout(token, order, NewKey());

        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Run(WatchTicketingJob.Name)));
        await Run(WatchTicketingJob.Name); // a later pass finds it settled

        var stored = await LoadOrder(order);
        stored.Timeline.Count(e => e.Reason == "Supplier cancellation requested").ShouldBe(1);
        stored.Items[0].SupplierCancelOutcome.ShouldBe(SupplierCancelOutcome.Cancelled);
        (await CountOutbox(order, "OrderPaymentReleaseRequested")).ShouldBe(1);
        (await CountOutbox(order, "OrderPaymentCaptureRequested")).ShouldBe(0);
    }

    [Fact]
    public async Task F12_a_booking_that_timed_out_and_was_not_made_fails_only_after_the_consistency_window_then_the_hold_is_released()
    {
        var token = Token();
        var order = await ReadyOrder(token, MockBookingScenarios.TimeoutNotBookedFamilyName);
        using var checkout = await Checkout(token, order, NewKey());
        checkout.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        await Run(ReconcileBookingsJob.Name);
        (await LoadOrder(order)).Items[0].Status.ShouldBe(OrderItemStatus.PendingConfirmation); // not found yet proves nothing

        api.Clock.Advance(TimeSpan.FromMinutes(16));
        await Run(ReconcileBookingsJob.Name);
        await Run("orders.outbox");
        await Run(ReconcilePaymentAttemptsJob.Name);

        (await LoadOrder(order)).Status.ShouldBe(OrderStatus.Failed);
        (await PaymentOf(order)).Status.ShouldBe(PaymentAttemptStatus.Voided);
    }

    [Fact]
    public async Task Checkout_needs_a_key_and_the_customers_own_order()
    {
        var token = Token();
        var order = await ReadyOrder(token);

        using var noKey = await Checkout(token, order, null);
        using var other = await Checkout(Token(), order, NewKey());

        (await Problem(noKey)).ShouldBe((HttpStatusCode.BadRequest, "idempotency-key-required"));
        (await Problem(other)).ShouldBe((HttpStatusCode.NotFound, "order-not-found"));
        (await CountPayments(order)).ShouldBe(0);
    }

    [Fact]
    public async Task Another_customer_learns_nothing_about_a_booked_order_or_a_payment_challenge()
    {
        var owner = Token();
        var booked = await ReadyOrder(owner);
        (await Checkout(owner, booked, NewKey())).Dispose();
        var challenged = await ReadyOrder(owner);
        using var challenge = await Checkout(owner, challenged, NewKey(), MockPaymentMethods.RequiresAction);
        (await Read(challenge)).GetProperty("customerAction").GetString().ShouldNotBeNullOrEmpty(); // the owner gets it

        var intruder = Token();
        foreach (var orderId in new[] { booked, challenged })
        {
            using var attempt = await Checkout(intruder, orderId, NewKey());
            var text = await attempt.Content.ReadAsStringAsync(Ct);
            attempt.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            text.ShouldNotContain("customerAction");
            text.ShouldNotContain("bookingReference");
        }
    }

    [Theory]
    [InlineData("two words")] // only visible ASCII (stored as varchar)
    [InlineData("k-01234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890")] // over 100
    public async Task A_missing_or_unusable_key_is_refused_before_anything_happens(string key)
    {
        var token = Token();
        var order = await ReadyOrder(token);

        using var response = await Checkout(token, order, key);

        (await Problem(response)).ShouldBe((HttpStatusCode.BadRequest, "idempotency-key-required"));
        (await CountPayments(order)).ShouldBe(0);
    }

    [Fact]
    public async Task A_decline_is_generic_and_the_order_can_be_paid_with_a_new_key()
    {
        var token = Token();
        var order = await ReadyOrder(token);

        using var declined = await Checkout(token, order, NewKey(), MockPaymentMethods.InsufficientFunds);
        using var paid = await Checkout(token, order, NewKey());

        var body = await Read(declined);
        (body.GetProperty("outcome").GetString(), body.GetProperty("payment").GetString()).ShouldBe(("Declined", "Declined"));
        body.ToString().ShouldNotContain("insufficient", Case.Insensitive);
        (await Read(paid)).GetProperty("outcome").GetString().ShouldBe("Booked");
    }

    // F-29 (PAY-04): a provider that cannot charge the order's currency exactly is refused before any attempt starts:
    // 422, nothing held, nothing counted, never rounded.
    [Fact]
    public async Task F29_checkout_in_an_unchargeable_currency_is_422_payment_not_available()
    {
        var token = Token();
        var order = await ReadyOrder(token);
        using var host = api.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPaymentProvider>();
            services.AddSingleton<IPaymentProvider, NoCurrencyProvider>();
        }));
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/orders/{order}/checkout") { Content = JsonContent.Create(new { paymentMethodToken = MockPaymentMethods.Approved }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Idempotency-Key", NewKey());

        using var checkout = await client.SendAsync(request, Ct);

        (await Problem(checkout)).ShouldBe((HttpStatusCode.UnprocessableEntity, "payment-not-available"));
        (await CountPayments(order)).ShouldBe(0);
        (await LoadOrder(order)).Status.ShouldBe(OrderStatus.AwaitingPayment);
    }

    /// <summary>The mock's id, holds and captures, but charges no currency (the port's CanCharge default): any write fails the test.</summary>
    private sealed class NoCurrencyProvider : IPaymentProvider
    {
        public string Id => MockPaymentProvider.ProviderId; // stands in for the mock, whose notifications stay composed

        public bool SupportsManualCapture => true;

        public Task<Result<PaymentSnapshot, ProviderError>> AuthorizeAsync(AuthorizationDetails details, CancellationToken cancellationToken) => throw new InvalidOperationException("Never authorized.");

        public Task<Result<PaymentSnapshot, ProviderError>> CaptureAsync(CaptureDetails details, CancellationToken cancellationToken) => throw new InvalidOperationException("Never captured.");

        public Task<Result<PaymentSnapshot, ProviderError>> VoidAsync(VoidDetails details, CancellationToken cancellationToken) => throw new InvalidOperationException("Never voided.");

        public Task<Result<PaymentRefund, ProviderError>> RefundAsync(RefundDetails details, CancellationToken cancellationToken) => throw new InvalidOperationException("Never refunded.");

        public Task<Result<PaymentLookup, ProviderError>> RetrieveAsync(PaymentReference reference, CancellationToken cancellationToken) => throw new InvalidOperationException("Never looked up.");

        public Task<Result<RefundLookup, ProviderError>> RetrieveRefundAsync(PaymentReference reference, OperationKey key, CancellationToken cancellationToken) => throw new InvalidOperationException("Never looked up.");
    }

    // ---------- Helpers ----------

    private static string Token() => TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow);

    private static string NewKey() => $"pay-{Guid.NewGuid():N}";

    // Search, select, revalidate, order, and give one adult traveller with the contact: ready to pay.
    private async Task<Guid> ReadyOrder(string token, string surname = "Lovelace", string email = "ada@example.com", string fare = "Saver")
    {
        using var client = api.CreateClient();
        var departure = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(30).ToString("yyyy-MM-dd");
        using var search = await client.PostAsJsonAsync("/api/v1/flights/searches", new { origin = "LHR", destination = "JFK", departureDate = departure }, Ct);
        var found = await Read(search);
        var searchId = found.GetProperty("searchId").GetGuid();
        var offerId = found.GetProperty("offers")[0].GetProperty("fareOptions").EnumerateArray()
            .Single(o => o.GetProperty("fare").GetProperty("family").GetString() == fare).GetProperty("offerId").GetGuid();

        using var select = await Send(HttpMethod.Post, "/api/v1/flights/selected-offers", token, new { searchId, offerId });
        var selected = (await Read(select)).GetProperty("selectedOfferId").GetGuid();
        using var revalidated = await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selected}/revalidations", token);
        revalidated.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var created = await Send(HttpMethod.Post, "/api/v1/orders", token, new { selectedOfferId = selected }, key: $"order-{Guid.NewGuid():N}");
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var orderId = (await Read(created)).GetProperty("orderId").GetGuid();

        using var travellers = await Send(HttpMethod.Put, $"/api/v1/orders/{orderId}/travellers", token, new
        {
            contact = new { email, phone = "+447700900123" },
            travellers = new[] { new { type = "Adult", givenNames = "Ada", surname, dateOfBirth = "1990-12-10", gender = "Female" } },
        });
        travellers.StatusCode.ShouldBe(HttpStatusCode.OK);
        return orderId;
    }

    private Task<HttpResponseMessage> Checkout(string token, Guid orderId, string? key, string paymentMethodToken = MockPaymentMethods.Approved) =>
        Send(HttpMethod.Post, $"/api/v1/orders/{orderId}/checkout", token, new { paymentMethodToken }, key);

    private sealed class OneAirline(string code, string name) : TravelBooking.Modules.Flights.Application.IAirlineDirectory
    {
        public TravelBooking.Modules.Flights.Application.Airline? Find(string carrierCode) => carrierCode == code ? new(code, name) : null;
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string url, string token, object? body = null, string? key = null)
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request, Ct);
    }

    private async Task<Notification> NoticeFor(Guid orderId)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<NotificationsDbContext>().Notifications.AsNoTracking().SingleAsync(n => n.OrderId == orderId, Ct);
    }

    private IReadOnlyList<EmailMessage> EmailsAbout(Guid orderId) =>
        [.. api.Services.GetRequiredService<RecordingEmailSender>().Sent.Where(m => m.TextBody.Contains(orderId.ToString(), StringComparison.Ordinal))];

    private async Task Run(string job)
    {
        var schedule = api.Services.GetServices<BackgroundJobSchedule>().Single(s => s.Name == job);
        using var scope = api.Services.CreateScope();
        await ((IBackgroundJob)scope.ServiceProvider.GetRequiredService(schedule.JobType)).RunOnceAsync(Ct);
    }

    private async Task<Order> LoadOrder(Guid orderId)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Orders.AsNoTracking()
            .Include(o => o.Items).Include(o => o.Timeline).AsSplitQuery().SingleAsync(o => o.Id == orderId, Ct);
    }

    private async Task<PaymentAttempt> PaymentOf(Guid orderId)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().PaymentAttempts.AsNoTracking()
            .Where(a => a.OrderId == orderId).OrderByDescending(a => a.CreatedAt).FirstAsync(Ct);
    }

    private async Task<int> CountPayments(Guid orderId)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().PaymentAttempts.CountAsync(a => a.OrderId == orderId, Ct);
    }

    private async Task<int> CountOutbox(Guid orderId, string eventName)
    {
        using var scope = api.Services.CreateScope();
        var id = orderId.ToString();
        return await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<OutboxMessage>()
            .CountAsync(m => m.Type.EndsWith(eventName) && m.Payload.Contains(id), Ct);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<(HttpStatusCode, string?)> Problem(HttpResponseMessage response) =>
        (response.StatusCode, (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Type);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
