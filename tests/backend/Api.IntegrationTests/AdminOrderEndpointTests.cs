using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.Integrations.Flights.Mock;
using TravelBooking.Integrations.Payments.Mock;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Orders.Infrastructure;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// Staff endpoints for orders (ADR 0008, ADR 0022), over HTTP with a real SQL Server: a separate route group that only a
/// staff token with MFA and the named permission may use (never a customer token), read-only queues and timelines, and
/// the way out of a booking's manual review by a supplier lookup, settled and audited in the same save (F-13).
/// </summary>
public sealed class AdminOrderEndpointTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _orders = "/api/admin/v1/orders";

    // ---------- Who may use the admin API ----------

    // The permission matrix, for every admin endpoint (testing rules): anonymous, a customer, staff without MFA, a token
    // carrying our reserved claims, an app-only token or one without an account are refused (401); a staff member
    // without the permission is forbidden (403).
    [Theory]
    [InlineData("GET", "")]
    [InlineData("GET", "/search?createdFrom=2000-01-01&createdTo=2000-01-31")] // BO-1 (F-92)
    [InlineData("GET", "/queue-counts")] // BO-1 (F-92)
    [InlineData("GET", "/9f3c1f0e-5d3b-4a55-9f86-2f6d3a0b1c11")]
    [InlineData("POST", "/9f3c1f0e-5d3b-4a55-9f86-2f6d3a0b1c11/items/0b6a4d1e-2c3b-4a55-9f86-2f6d3a0b1c22/review-checks")]
    [InlineData("POST", "/9f3c1f0e-5d3b-4a55-9f86-2f6d3a0b1c11/items/0b6a4d1e-2c3b-4a55-9f86-2f6d3a0b1c22/review-outcomes")]
    [InlineData("POST", "/9f3c1f0e-5d3b-4a55-9f86-2f6d3a0b1c11/items/0b6a4d1e-2c3b-4a55-9f86-2f6d3a0b1c22/supplier-cancellations")]
    public async Task Only_a_staff_member_with_MFA_and_the_permission_may_use_each_admin_endpoint(string method, string path)
    {
        var url = _orders + path;
        var body = method == "POST" ? new { reason = "TICKET-1" } : null;
        string?[] refused =
        [
            null,
            TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow),
            TestStaffTokens.For(TestStaffTokens.Operations, mfa: false),
            TestStaffTokens.For(TestStaffTokens.Operations, extraClaims: [new Claim("TB_PERMISSION", "orders.read")]),
            TestStaffTokens.For(TestStaffTokens.Operations, extraClaims: [new Claim("idtyp", "app")]),
            TestStaffTokens.For(objectId: null),
        ];

        foreach (var token in refused)
        {
            using var response = await Send(new HttpMethod(method), url, token, body);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using var unassigned = await Send(new HttpMethod(method), url, TestStaffTokens.For(TestStaffTokens.Unassigned), body);
        using var operations = await Send(new HttpMethod(method), url, Staff(), body);
        unassigned.StatusCode.ShouldBe(HttpStatusCode.Forbidden); // signed in, but no role grants the permission
        operations.StatusCode.ShouldNotBe(HttpStatusCode.Unauthorized);
        operations.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task With_a_tenant_scope_required_a_staff_token_without_it_is_forbidden()
    {
        using var scoped = api.WithWebHostBuilder(b => b.UseSetting("Authentication:Staff:RequiredScope", "staff.operations"));
        using var client = scoped.CreateClient();

        using var without = await SendWith(client, TestStaffTokens.For(TestStaffTokens.Operations));
        using var with = await SendWith(client, TestStaffTokens.For(TestStaffTokens.Operations, extraClaims: [new Claim("scp", "staff.operations")]));

        (without.StatusCode, with.StatusCode).ShouldBe((HttpStatusCode.Forbidden, HttpStatusCode.OK));

        static async Task<HttpResponseMessage> SendWith(HttpClient client, string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _orders);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await client.SendAsync(request, Ct);
        }
    }

    [Theory]
    [InlineData("staff-operations", "Operations", "staff-operations", "Administrator")] // one account twice
    [InlineData("staff-x", "SuperUser", null, null)] // an unknown role
    public void Invalid_role_assignments_stop_the_host_at_startup(string firstId, string firstRole, string? secondId, string? secondRole)
    {
        using var host = api.WithWebHostBuilder(b =>
        {
            b.UseSetting("Access:RoleAssignments:0:ObjectId", firstId);
            b.UseSetting("Access:RoleAssignments:0:Roles:0", firstRole);
            if (secondId is not null)
            {
                b.UseSetting("Access:RoleAssignments:1:ObjectId", secondId);
                b.UseSetting("Access:RoleAssignments:1:Roles:0", secondRole);
            }
        });

        Should.Throw<Microsoft.Extensions.Options.OptionsValidationException>(() => host.CreateClient());
    }

    [Fact]
    public async Task A_staff_token_never_works_on_customer_endpoints()
    {
        using var response = await Send(HttpMethod.Get, "/api/v1/customers/me", Staff());

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------- Queues and timelines ----------

    [Fact]
    public async Task The_review_queue_and_an_orders_timeline_show_operations_data_but_no_personal_data()
    {
        var orderId = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName);

        var queue = await ReadAll(ManualReviewQueue());
        using var detail = await Send(HttpMethod.Get, $"{_orders}/{orderId}", Staff());
        var body = await detail.Content.ReadAsStringAsync(Ct);

        queue.ShouldContain(orderId);
        detail.StatusCode.ShouldBe(HttpStatusCode.OK);
        var timeline = JsonDocument.Parse(body).RootElement.GetProperty("timeline");
        timeline.EnumerateArray().Select(e => e.GetProperty("toStatus").GetString()).ShouldContain("ManualReview");
        body.ShouldNotContain("Ada", Case.Sensitive);
        body.ShouldNotContain("ada@example.com");
        (await Send(HttpMethod.Get, $"{_orders}/{Guid.NewGuid()}", Staff())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Paging_through_the_queue_never_skips_orders_created_at_the_same_instant()
    {
        var first = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName);
        var second = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName); // the clock did not move: same CreatedAt

        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            using var page = await Send(HttpMethod.Get, $"{_orders}?itemStatus=ManualReview&limit=1" + (cursor is null ? string.Empty : $"&cursor={cursor}"), Staff());
            var body = await Read(page);
            seen.AddRange(body.GetProperty("orders").EnumerateArray().Select(o => o.GetProperty("orderId").GetGuid()));
            cursor = body.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        seen.ShouldContain(first);
        seen.ShouldContain(second);
        seen.ShouldBeUnique();
    }

    [Fact]
    public async Task The_staff_api_has_its_own_document_and_never_appears_in_the_customer_contract()
    {
        using var client = api.CreateClient();

        var customer = await client.GetStringAsync("/openapi/v1.json", Ct);
        var staff = await client.GetStringAsync("/openapi/admin-v1.json", Ct);

        customer.ShouldNotContain("/api/admin");
        staff.ShouldContain("/api/admin/v1/orders/{orderId}/items/{itemId}/review-checks");
    }

    [Theory]
    [InlineData("?itemStatus=Confirmed")] // not an operations queue
    [InlineData("?limit=51")]
    [InlineData("?cursor=not-a-cursor")]
    [InlineData("?cursor=123")] // the time without the order id
    public async Task An_invalid_queue_query_is_a_client_error(string query)
    {
        using var response = await Send(HttpMethod.Get, _orders + query, Staff());

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------- Manual review: settled by a supplier lookup only ----------

    [Fact]
    public async Task A_booking_in_review_found_at_the_supplier_is_confirmed_charged_and_audited()
    {
        var orderId = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName);
        var itemId = (await LoadOrder(orderId)).Items[0].Id;

        using var check = await Check(orderId, itemId, "TICKET-123");

        check.StatusCode.ShouldBe(HttpStatusCode.OK);
        var result = await Read(check);
        (result.GetProperty("itemStatus").GetString(), result.GetProperty("resolved").GetBoolean()).ShouldBe(("Confirmed", true));
        var order = await LoadOrder(orderId);
        var confirmation = order.Timeline.Single(e => e is { FromStatus: "ManualReview", ToStatus: "Confirmed" });
        confirmation.Actor.ShouldStartWith("staff:"); // the confirmation, by the staff member
        await IssueTickets();
        (await CountOutbox(orderId, "OrderPaymentCaptureRequested")).ShouldBe(1);
        var audit = (await AuditEntries(itemId)).ShouldHaveSingleItem();
        (audit.Action, audit.Before, audit.After).ShouldBe(("bookings.review.check", "ManualReview", "Confirmed; TICKET-123"));
        audit.Actor.ShouldBe(confirmation.Actor);
    }

    [Fact]
    public async Task Not_found_inside_the_window_settles_nothing_and_after_it_fails_the_booking_and_releases_the_hold()
    {
        var orderId = await OrderInReview(MockBookingScenarios.TimeoutNotBookedFamilyName);
        var itemId = (await LoadOrder(orderId)).Items[0].Id;

        using var early = await Check(orderId, itemId, "TICKET-200");
        (await Read(early)).GetProperty("resolved").GetBoolean().ShouldBeFalse();
        (await LoadOrder(orderId)).Items[0].Status.ShouldBe(OrderItemStatus.ManualReview);

        api.Clock.Advance(TimeSpan.FromMinutes(16));
        using var later = await Check(orderId, itemId, "TICKET-200");

        (await Read(later)).GetProperty("itemStatus").GetString().ShouldBe("Failed");
        (await CountOutbox(orderId, "OrderPaymentReleaseRequested")).ShouldBe(1);
        (await CountOutbox(orderId, "OrderPaymentCaptureRequested")).ShouldBe(0);
        (await AuditEntries(itemId)).Count.ShouldBe(2);
    }

    // ---------- Manual review: a person's outcome (ADR 0025) ----------

    [Fact]
    public async Task A_booking_cancelled_at_the_supplier_charges_nothing_releases_the_hold_and_tells_the_customer()
    {
        var orderId = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName, seenBooking: "mock:WRONG1");
        var itemId = (await LoadOrder(orderId)).Items[0].Id;

        using var noEvidence = await Outcome(orderId, itemId, new { outcome = "CancelledAtSupplier", reason = "TICKET-401" });
        noEvidence.StatusCode.ShouldBe(HttpStatusCode.BadRequest); // the supplier desk's reference is the evidence
        using var cancelled = await Outcome(orderId, itemId, new { outcome = "CancelledAtSupplier", supplierReference = "DESK-CXL-77", reason = "TICKET-401" });

        (await Read(cancelled)).GetProperty("itemStatus").GetString().ShouldBe("Failed");
        var order = await LoadOrder(orderId);
        order.Timeline[^2].ProviderReference.ShouldBe("DESK-CXL-77");
        (await CountOutbox(orderId, "OrderPaymentReleaseRequested")).ShouldBe(1);
        (await CountOutbox(orderId, "OrderPaymentCaptureRequested")).ShouldBe(0);
        (await CountOutbox(orderId, "OrderBookingSettled")).ShouldBe(1);
        var audit = (await AuditEntries(itemId)).ShouldHaveSingleItem();
        (audit.Action, audit.After).ShouldBe(("bookings.review.outcome", "Failed (CancelledAtSupplier; seen booking mock:WRONG1; supplier reference DESK-CXL-77); TICKET-401"));
        using var again = await Outcome(orderId, itemId, new { outcome = "CancelledAtSupplier", supplierReference = "DESK-CXL-77", reason = "TICKET-401" });
        (await Problem(again)).ShouldBe((HttpStatusCode.Conflict, "not-in-review"));
    }

    [Fact]
    public async Task A_booking_seen_not_as_agreed_is_accepted_only_with_both_confirmations_and_is_never_charged_before_its_tickets()
    {
        var orderId = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName, seenBooking: "mock:SEEN42");
        var itemId = (await LoadOrder(orderId)).Items[0].Id;

        using var unconfirmed = await Outcome(orderId, itemId, new { outcome = "AcceptAsBooked", sameTravellersAndFlights = true, reason = "TICKET-402" });
        unconfirmed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var accepted = await Outcome(orderId, itemId,
            new { outcome = "AcceptAsBooked", sameTravellersAndFlights = true, priceNotAboveAgreed = true, reason = "TICKET-402" });

        (await Read(accepted)).GetProperty("itemStatus").GetString().ShouldBe("Confirmed");
        var order = await LoadOrder(orderId);
        (order.Items[0].ProviderId, order.Items[0].SupplierLocator).ShouldBe(("mock", "SEEN42"));
        // Charged only once ticketed, and tickets are never issued above the agreed price (ADR 0036).
        (await CountOutbox(orderId, "OrderPaymentCaptureRequested")).ShouldBe(0);
        order.Items[0].AwaitsTickets.ShouldBeTrue();
    }

    [Fact]
    public async Task Nothing_is_accepted_when_no_supplier_booking_was_ever_seen()
    {
        var orderId = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName); // unknown, not a mismatch
        var itemId = (await LoadOrder(orderId)).Items[0].Id;

        using var accepted = await Outcome(orderId, itemId,
            new { outcome = "AcceptAsBooked", sameTravellersAndFlights = true, priceNotAboveAgreed = true, reason = "TICKET-403" });
        using var withoutPermission = await Send(HttpMethod.Post, $"{_orders}/{orderId}/items/{itemId}/review-outcomes", TestStaffTokens.For(TestStaffTokens.Privacy),
            new { outcome = "CancelledAtSupplier", supplierReference = "DESK-1", reason = "TICKET-403" });

        using var cancelled = await Outcome(orderId, itemId, new { outcome = "CancelledAtSupplier", supplierReference = "DESK-2", reason = "TICKET-403" });

        (await Problem(accepted)).ShouldBe((HttpStatusCode.Conflict, "no-supplier-booking-seen"));
        (await Problem(cancelled)).ShouldBe((HttpStatusCode.Conflict, "no-supplier-booking-seen")); // only a lookup releases this hold
        (await CountOutbox(orderId, "OrderPaymentReleaseRequested")).ShouldBe(0);
        withoutPermission.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await LoadOrder(orderId)).Items[0].Status.ShouldBe(OrderItemStatus.ManualReview);
    }

    // Concurrency (testing rules): outcomes recorded at the same moment settle the payment exactly once.
    [Fact]
    public async Task Parallel_outcomes_charge_once_and_notify_once()
    {
        var orderId = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName, seenBooking: "mock:PAR77");
        var itemId = (await LoadOrder(orderId)).Items[0].Id;
        var accept = new { outcome = "AcceptAsBooked", sameTravellersAndFlights = true, priceNotAboveAgreed = true, reason = "TICKET-404" };

        var responses = await Task.WhenAll(
            Outcome(orderId, itemId, accept), Outcome(orderId, itemId, accept),
            Outcome(orderId, itemId, new { outcome = "CancelledAtSupplier", supplierReference = "DESK-404", reason = "TICKET-404" }),
            Check(orderId, itemId, "TICKET-404"));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBeGreaterThanOrEqualTo(1);
        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.Conflict);
        await IssueTickets(); // an accepted flight settles only through its tickets (here refused: the seen booking is not the mock's)
        var settled = (await CountOutbox(orderId, "OrderPaymentCaptureRequested")) + (await CountOutbox(orderId, "OrderPaymentReleaseRequested"));
        settled.ShouldBe(1);
        (await CountOutbox(orderId, "OrderBookingSettled")).ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    private Task<HttpResponseMessage> Outcome(Guid orderId, Guid itemId, object body) =>
        Send(HttpMethod.Post, $"{_orders}/{orderId}/items/{itemId}/review-outcomes", Staff(), body);

    [Fact]
    public async Task Only_items_in_review_can_be_checked_and_a_reason_is_required()
    {
        var orderId = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName);
        var itemId = (await LoadOrder(orderId)).Items[0].Id;
        (await Check(orderId, itemId, "TICKET-1")).Dispose(); // confirmed now

        using var again = await Check(orderId, itemId, "TICKET-1");
        using var unknown = await Check(orderId, Guid.NewGuid(), "TICKET-1");
        using var noReason = await Check(orderId, itemId, "x");
        using var notAReference = await Check(orderId, itemId, "pax <b>Ada</b> dob 1990"); // only a ticket reference or a plain note
        using var withoutPermission = await Send(HttpMethod.Post, $"{_orders}/{orderId}/items/{itemId}/review-checks", TestStaffTokens.For(TestStaffTokens.Unassigned), new { reason = "TICKET-1" });

        var repeat = (await again.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!;
        (again.StatusCode, repeat.Type).ShouldBe((HttpStatusCode.Conflict, "not-in-review"));
        repeat.Extensions["itemStatus"]!.ToString().ShouldBe("Confirmed"); // where it stands
        (await Problem(unknown)).ShouldBe((HttpStatusCode.NotFound, "order-item-not-found"));
        noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        notAReference.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        withoutPermission.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Parallel_checks_of_one_booking_confirm_it_once_and_charge_once()
    {
        var orderId = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName);
        var itemId = (await LoadOrder(orderId)).Items[0].Id;

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Check(orderId, itemId, "TICKET-9")));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBeGreaterThanOrEqualTo(1);
        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.Conflict);
        (await LoadOrder(orderId)).Timeline.Count(e => e is { FromStatus: "ManualReview", ToStatus: "Confirmed" }).ShouldBe(1);
        (await CountOutbox(orderId, "OrderPaymentCaptureRequested")).ShouldBe(0); // charged only once ticketed (ADR 0036)
        await IssueTickets();
        (await CountOutbox(orderId, "OrderPaymentCaptureRequested")).ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    // ---------- F-28: booked after release (ADR 0040) ----------

    [Fact]
    public async Task F28_queue_lists_booked_after_release()
    {
        var (orderId, itemId) = await LateBooking(released: true);

        using var page = await Send(HttpMethod.Get, $"{_orders}?itemStatus=BookedAfterRelease&limit=50", Staff());

        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        var order = (await Read(page)).GetProperty("orders").EnumerateArray().Single(o => o.GetProperty("orderId").GetGuid() == orderId);
        order.GetProperty("status").GetString().ShouldBe("Failed"); // never charged: as the customer sees it
        order.GetProperty("paymentSettlementRequestedAt").ValueKind.ShouldBe(JsonValueKind.String);
        var item = order.GetProperty("items")[0];
        (item.GetProperty("itemId").GetGuid(), item.GetProperty("status").GetString()).ShouldBe((itemId, "ManualReview"));
        item.GetProperty("bookedAfterReleaseAt").ValueKind.ShouldBe(JsonValueKind.String);
        using var unknown = await Send(HttpMethod.Get, $"{_orders}?itemStatus=Failed", Staff());
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest); // Failed is not a queue
    }

    [Fact]
    public async Task F28_supplier_cancellation_permission_matrix()
    {
        var (orderId, itemId) = await LateBooking(released: true);
        var url = $"{_orders}/{orderId}/items/{itemId}/supplier-cancellations";

        foreach (var role in new[] { TestStaffTokens.Finance, TestStaffTokens.Commercial, TestStaffTokens.Privacy })
        {
            using var forbidden = await Send(HttpMethod.Post, url, TestStaffTokens.For(role), new { reason = "TICKET-28" });
            forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using var customer = await Send(HttpMethod.Post, url, TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow), new { reason = "TICKET-28" });
        customer.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await LoadOrder(orderId)).Items[0].Status.ShouldBe(OrderItemStatus.ManualReview); // nothing was sent
    }

    [Fact]
    public async Task F28_parallel_cancel_requests_send_once()
    {
        var (orderId, itemId) = await LateBooking(released: true);
        var url = $"{_orders}/{orderId}/items/{itemId}/supplier-cancellations";

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send(HttpMethod.Post, url, Staff(), new { reason = "TICKET-28" })));

        responses.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
        responses.Where(r => !r.IsSuccessStatusCode).ShouldAllBe(r => r.StatusCode == HttpStatusCode.Conflict);
        var order = await LoadOrder(orderId);
        order.Items[0].Status.ShouldBe(OrderItemStatus.Cancelled);
        order.Timeline.Count(e => e.Reason.StartsWith("Cancellation sent to the supplier by operations", StringComparison.Ordinal)).ShouldBe(1);
        (await AuditEntries(itemId)).Count(a => a.Action == "bookings.review.supplier-cancel" && a.After!.StartsWith("CancellationPending", StringComparison.Ordinal)).ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task F28_accept_after_release_is_409_hold_released()
    {
        var (orderId, itemId) = await LateBooking(released: true);

        using var accept = await Send(HttpMethod.Post, $"{_orders}/{orderId}/items/{itemId}/review-outcomes", Staff(),
            new { outcome = "AcceptAsBooked", sameTravellersAndFlights = true, priceNotAboveAgreed = true, reason = "TICKET-28" });
        using var desk = await Send(HttpMethod.Post, $"{_orders}/{orderId}/items/{itemId}/review-outcomes", Staff(),
            new { outcome = "CancelledAtSupplier", supplierReference = "DESK-28", reason = "TICKET-28" });

        (await Problem(accept)).ShouldBe((HttpStatusCode.Conflict, "hold-released"));
        (await Problem(desk)).ShouldBe((HttpStatusCode.Conflict, "supplier-cancel-first"));
        (await LoadOrder(orderId)).Items[0].Status.ShouldBe(OrderItemStatus.ManualReview);
    }

    [Fact]
    public async Task F28_late_booking_cancelled_at_supplier_never_charged()
    {
        var (orderId, itemId) = await LateBooking(released: true);

        using var cancel = await Send(HttpMethod.Post, $"{_orders}/{orderId}/items/{itemId}/supplier-cancellations", Staff(), new { reason = "TICKET-28" });
        using var repeat = await Send(HttpMethod.Post, $"{_orders}/{orderId}/items/{itemId}/supplier-cancellations", Staff(), new { reason = "TICKET-28" });

        cancel.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Read(cancel)).GetProperty("status").GetString().ShouldBe("Cancelled");
        (await Problem(repeat)).ShouldBe((HttpStatusCode.Conflict, "not-booked-after-release"));
        await IssueTickets(); // the Worker's ticketing watch: nothing to ticket or look up
        var order = await LoadOrder(orderId);
        (order.Items[0].Status, order.Status).ShouldBe((OrderItemStatus.Cancelled, OrderStatus.Failed));
        order.Timeline.Last().Reason.ShouldBe("Cancelled at the supplier; never charged; no refund due");
        (await CountOutbox(orderId, nameof(Modules.Orders.Contracts.OrderPaymentCaptureRequested))).ShouldBe(0);
        (await CountOutbox(orderId, nameof(Modules.Orders.Contracts.OrderCancellationRecorded))).ShouldBe(0);
    }

    // ---------- BO-1: the order search and the dashboard counts ----------

    // F-92: a surname search needs customers.read (Finance has orders.read only): 403 and a security event, nothing returned.
    [Fact]
    public async Task Searching_by_surname_without_customers_read_is_forbidden()
    {
        var log = new SecurityLog();
        using var host = api.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(log)));
        using var client = host.CreateClient();

        using var finance = await SendWith(client, $"{_orders}/search?surname=Doe", TestStaffTokens.For(TestStaffTokens.Finance));
        using var operations = await SendWith(client, $"{_orders}/search?surname=Doe", Staff());

        (await Problem(finance)).ShouldBe((HttpStatusCode.Forbidden, "customers-read-required"));
        (await finance.Content.ReadAsStringAsync(Ct)).ShouldNotContain("orders\"");
        operations.StatusCode.ShouldBe(HttpStatusCode.OK);
        log.Events.ShouldContain("StaffAuthorizationDenied");
        log.Messages.ShouldNotContain(m => m.Contains("Doe", StringComparison.Ordinal)); // the term is never logged

        static async Task<HttpResponseMessage> SendWith(HttpClient client, string url, string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await client.SendAsync(request, Ct);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("?itemStatus=ManualReview")]
    [InlineData("?product=Flight&limit=10")]
    public async Task A_search_without_a_reference_ticket_surname_or_date_is_a_client_error(string query)
    {
        using var response = await Send(HttpMethod.Get, $"{_orders}/search{query}", Staff());

        (await Problem(response)).ShouldBe((HttpStatusCode.BadRequest, "search-criteria-required"));
    }

    [Theory]
    [InlineData("createdFrom=2000-01-10&createdTo=2000-01-09", "invalid-date-range")] // to before from
    [InlineData("createdFrom=2000-01-01&createdTo=2000-04-02", "invalid-date-range")] // 93 days
    [InlineData("createdTo=2000-01-09", "invalid-date-range")] // to without from
    [InlineData("createdFrom=2000-1-1", "invalid-date-range")]
    [InlineData("q=ABC123&itemStatus=Nope", "invalid-query")]
    [InlineData("q=ABC123&itemStatus=3", "invalid-query")]
    [InlineData("q=ABC123&product=Train", "invalid-query")]
    [InlineData("ticketNumber=12,34", "invalid-query")]
    [InlineData("ticketNumber=1-2", "invalid-query")] // under 3 once its hyphens are dropped
    [InlineData("surname=D0e", "invalid-query")]
    [InlineData("q=ABC123&limit=51", "invalid-query")]
    [InlineData("q=ABC123&cursor=bad", "invalid-cursor")]
    public async Task An_invalid_date_range_or_over_92_days_is_a_client_error(string query, string problem)
    {
        using var response = await Send(HttpMethod.Get, $"{_orders}/search?{query}", Staff());
        using var longest = await Send(HttpMethod.Get, $"{_orders}/search?createdFrom=2000-01-01&createdTo=2000-04-01", Staff()); // 92 days

        (await Problem(response)).ShouldBe((HttpStatusCode.BadRequest, problem));
        longest.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // The plan's acceptance: support finds an order from a call, by the day it was made and where it stands.
    [Fact]
    public async Task Support_finds_an_order_by_date_and_status()
    {
        var orderId = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName);
        var today = Today();

        (await SearchAll($"createdFrom={today}&itemStatus=ManualReview")).ShouldContain(orderId);
        (await SearchAll($"createdFrom={today}&itemStatus=Confirmed")).ShouldNotContain(orderId);
        (await SearchAll($"createdFrom={DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture).AddDays(-30):yyyy-MM-dd}&createdTo={DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture).AddDays(-1):yyyy-MM-dd}"))
            .ShouldNotContain(orderId);
    }

    [Fact]
    public async Task Product_and_item_status_filters_combine_with_the_date_range()
    {
        var orderId = await PendingOrder(MockBookingScenarios.TimeoutBookedFamilyName);
        var today = Today();

        (await SearchAll($"createdFrom={today}&createdTo={today}&product=Flight&itemStatus=PendingConfirmation")).ShouldContain(orderId);
        (await SearchAll($"createdFrom={today}&product=Hotel&itemStatus=PendingConfirmation")).ShouldNotContain(orderId);
        (await SearchAll($"createdFrom={today}&product=Flight&itemStatus=ManualReview")).ShouldNotContain(orderId);
    }

    [Fact]
    public async Task Search_by_ticket_number_matches_a_whole_ticket_only()
    {
        var orderId = await PendingOrder(MockBookingScenarios.TimeoutBookedFamilyName);
        var first = $"125{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}";
        var second = $"125{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}";
        using (var scope = api.Services.CreateScope())
        {
            // Test data: the item's issued tickets, as ticketing records them (comma-separated).
            await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<OrderItem>()
                .Where(i => EF.Property<Guid>(i, "OrderId") == orderId)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.TicketNumbers, $"{first},{second}"), Ct);
        }

        (await SearchAll($"ticketNumber={first}")).ShouldBe([orderId]);
        (await SearchAll($"ticketNumber={second}")).ShouldBe([orderId]);
        (await SearchAll($"ticketNumber={first[..^1]}")).ShouldBeEmpty(); // part of a ticket is not a match
        (await SearchAll($"ticketNumber={first[1..]}")).ShouldBeEmpty();
    }

    // The printed form (airline code, hyphen, serial) finds the supplier's bare number, and the other way round.
    [Fact]
    public async Task Search_by_ticket_number_ignores_hyphens_and_spaces_on_both_sides()
    {
        var bare = await PendingOrder(MockBookingScenarios.TimeoutBookedFamilyName);
        var hyphenated = await PendingOrder(MockBookingScenarios.TimeoutBookedFamilyName);
        var first = $"125{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}";
        var second = $"125{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}";
        using (var scope = api.Services.CreateScope())
        {
            // Test data: one supplier returns bare numbers, another the printed form.
            var items = scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<OrderItem>();
            await items.Where(i => EF.Property<Guid>(i, "OrderId") == bare).ExecuteUpdateAsync(set => set.SetProperty(i => i.TicketNumbers, first), Ct);
            await items.Where(i => EF.Property<Guid>(i, "OrderId") == hyphenated)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.TicketNumbers, $"{second[..3]}-{second[3..]}"), Ct);
        }

        (await SearchAll($"ticketNumber={first[..3]}-{first[3..]}")).ShouldBe([bare]);
        (await SearchAll($"ticketNumber={Uri.EscapeDataString($"{first[..3]} {first[3..]}")}")).ShouldBe([bare]);
        (await SearchAll($"ticketNumber={second}")).ShouldBe([hyphenated]);
        (await SearchAll($"ticketNumber={second[..3]}-{second[3..]}")).ShouldBe([hyphenated]);
        (await SearchAll($"ticketNumber={first[..3]}-{first[3..^1]}")).ShouldBeEmpty(); // still a whole ticket only
    }

    [Fact]
    public async Task Search_by_surname_returns_ids_never_names()
    {
        var surname = UniqueSurname();
        var (orderId, _) = await CheckoutOrder(surname);

        using var response = await Send(HttpMethod.Get, $"{_orders}/search?surname={surname.ToLowerInvariant()}", Staff());

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.ShouldNotContain(surname, Case.Insensitive);
        body.ShouldNotContain(_searchedGivenName, Case.Insensitive);
        var page = JsonDocument.Parse(body).RootElement;
        page.GetProperty("orders").EnumerateArray().Select(o => o.GetProperty("orderId").GetGuid()).ShouldBe([orderId]);
        page.GetProperty("surnameMatchesCapped").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task An_anonymised_traveller_is_never_found_by_surname()
    {
        var surname = UniqueSurname();
        var (orderId, _) = await CheckoutOrder(surname);
        (await SearchAll($"surname={surname}")).ShouldBe([orderId]);
        using (var scope = api.Services.CreateScope())
        {
            var customers = scope.ServiceProvider.GetRequiredService<TravelBooking.Modules.Customers.Infrastructure.CustomersDbContext>();
            var set = await customers.Set<TravelBooking.Modules.Customers.Domain.OrderTravellerSet>().Include(s => s.Travellers).SingleAsync(s => s.OrderId == orderId, Ct);
            set.Anonymise(api.Clock.GetUtcNow());
            await customers.SaveChangesAsync(Ct);
        }

        (await SearchAll($"surname={surname}")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Paging_newest_first_never_skips_orders_created_at_the_same_instant()
    {
        var surname = UniqueSurname();
        List<Guid> created = [];
        for (var i = 0; i < 3; i++)
        {
            created.Add((await CheckoutOrder(surname)).OrderId);
        }

        var instant = api.Clock.GetUtcNow();
        using (var scope = api.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Orders.Where(o => created.Contains(o.Id))
                .ExecuteUpdateAsync(set => set.SetProperty(o => o.CreatedAt, instant), Ct); // test data: one instant for all three
        }

        var paged = await SearchAll($"surname={surname}", pageSize: 1);

        paged.Count.ShouldBe(3);
        paged.ShouldBeUnique();
        paged.ShouldBe(created.OrderByDescending(id => new System.Data.SqlTypes.SqlGuid(id))); // then by id, newest first, as SQL Server orders ids
    }

    // A surname with more orders than the lookup returns at once (a cap of 1 here, 500 in production): the date range
    // still applies first, so an older order is found and a newer one outside the range is not.
    [Fact]
    public async Task A_common_surname_with_a_date_range_finds_an_older_order_newest_first()
    {
        var surname = UniqueSurname();
        var (march10, march5, recent) = ((await CheckoutOrder(surname)).OrderId, (await CheckoutOrder(surname)).OrderId, (await CheckoutOrder(surname)).OrderId);
        await SetCreatedAt(march10, new DateTimeOffset(2001, 3, 10, 9, 0, 0, TimeSpan.Zero));
        await SetCreatedAt(march5, new DateTimeOffset(2001, 3, 5, 9, 0, 0, TimeSpan.Zero));
        using var host = SearchBounds(new OrderSearchOptions { SurnameMatchLimit = 1, ScanBatchSize = 2, MaxScannedOrders = 1000 });

        using var page = await SendTo(host, $"{_orders}/search?surname={surname}&createdFrom=2001-03-01&createdTo=2001-03-31");
        var body = await Read(page);

        body.GetProperty("orders").EnumerateArray().Select(o => o.GetProperty("orderId").GetGuid()).ShouldBe([march10, march5]);
        body.GetProperty("surnameMatchesCapped").GetBoolean().ShouldBeFalse();
        (await SearchAll($"surname={surname}&createdFrom=2001-03-01&createdTo=2001-03-31&product=Hotel", host: host)).ShouldBeEmpty();
        using var wide = SearchBounds(new OrderSearchOptions { SurnameMatchLimit = 1, ScanBatchSize = 500, MaxScannedOrders = 5000 });
        (await SearchAll($"surname={surname}", host: wide)).ShouldBe([recent, march10, march5]);
    }

    // When one request has checked its most orders without filling the page, it says so and its cursor continues the
    // search: nothing is skipped, and the order stays newest first.
    [Fact]
    public async Task A_surname_search_that_reaches_its_bound_says_so_and_continues_from_the_cursor()
    {
        var surname = UniqueSurname();
        var (later, earlier) = ((await CheckoutOrder(surname)).OrderId, (await CheckoutOrder(surname)).OrderId);
        await SetCreatedAt(later, new DateTimeOffset(2002, 6, 20, 9, 0, 0, TimeSpan.Zero));
        await SetCreatedAt(earlier, new DateTimeOffset(2002, 6, 2, 9, 0, 0, TimeSpan.Zero));
        using var host = SearchBounds(new OrderSearchOptions { SurnameMatchLimit = 1, ScanBatchSize = 1, MaxScannedOrders = 1 });

        using var first = await SendTo(host, $"{_orders}/search?surname={surname}&createdFrom=2002-06-01&createdTo=2002-06-30");
        var page = await Read(first);

        page.GetProperty("orders").EnumerateArray().Select(o => o.GetProperty("orderId").GetGuid()).ShouldBe([later]);
        page.GetProperty("surnameMatchesCapped").GetBoolean().ShouldBeTrue();
        page.GetProperty("nextCursor").GetString().ShouldNotBeNull();
        (await SearchAll($"surname={surname}&createdFrom=2002-06-01&createdTo=2002-06-30", host: host)).ShouldBe([later, earlier]);
    }

    [Fact]
    public async Task Paging_follows_newest_first_by_creation_time()
    {
        var surname = UniqueSurname();
        List<Guid> created = [];
        for (var i = 0; i < 3; i++)
        {
            created.Add((await CheckoutOrder(surname)).OrderId);
        }

        // Test data: the first order created is the newest, so the result cannot follow the insert order by chance.
        var instant = api.Clock.GetUtcNow();
        for (var i = 0; i < created.Count; i++)
        {
            await SetCreatedAt(created[i], instant.AddMinutes(-i));
        }

        (await SearchAll($"surname={surname}", pageSize: 1)).ShouldBe(created);
        (await SearchAll($"surname={surname}", pageSize: 2)).ShouldBe(created);
    }

    [Fact]
    public async Task Queue_counts_match_the_queues_and_omit_counts_the_caller_may_not_list()
    {
        await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName);
        await PendingOrder(MockBookingScenarios.TimeoutBookedFamilyName);

        using var operations = await Send(HttpMethod.Get, $"{_orders}/queue-counts", Staff());
        using var finance = await Send(HttpMethod.Get, $"{_orders}/queue-counts", TestStaffTokens.For(TestStaffTokens.Finance));
        var counts = await Read(operations);
        var financeCounts = await Read(finance);

        foreach (var (queue, property) in new[]
        {
            ("ManualReview", "manualReview"), ("PendingConfirmation", "pendingConfirmation"), ("Booking", "booking"),
            ("CancellationPending", "cancellationPending"), ("BookedAfterRelease", "bookedAfterRelease"),
        })
        {
            counts.GetProperty(property).GetInt32().ShouldBe((await QueueAll(queue)).Count, queue);
        }

        counts.GetProperty("manualReview").GetInt32().ShouldBeGreaterThanOrEqualTo(1);
        counts.GetProperty("pendingConfirmation").GetInt32().ShouldBeGreaterThanOrEqualTo(1);
        // Operations lists cancellation requests (refunds.request) and dead letters (outbox.read), not refund approvals.
        counts.GetProperty("openCancellationRequests").ValueKind.ShouldBe(JsonValueKind.Number);
        counts.GetProperty("outboxDeadLetters").ValueKind.ShouldBe(JsonValueKind.Number);
        counts.GetProperty("refundsAwaitingApproval").ValueKind.ShouldBe(JsonValueKind.Null);
        // Finance lists refund approvals only.
        financeCounts.GetProperty("refundsAwaitingApproval").ValueKind.ShouldBe(JsonValueKind.Number);
        financeCounts.GetProperty("openCancellationRequests").ValueKind.ShouldBe(JsonValueKind.Null);
        financeCounts.GetProperty("outboxDeadLetters").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task The_order_timeline_shows_the_staff_members_name()
    {
        var orderId = await OrderInReview(MockBookingScenarios.TimeoutBookedFamilyName);
        var itemId = (await LoadOrder(orderId)).Items[0].Id;
        var named = TestStaffTokens.For(TestStaffTokens.Operations, extraClaims: [new Claim("name", "Olive Operations")]);

        using var check = await Send(HttpMethod.Post, $"{_orders}/{orderId}/items/{itemId}/review-checks", named, new { reason = "TICKET-9" });
        using var details = await Send(HttpMethod.Get, $"{_orders}/{orderId}", Staff());

        check.StatusCode.ShouldBe(HttpStatusCode.OK);
        var timeline = (await Read(details)).GetProperty("timeline").EnumerateArray().ToList();
        var byStaff = timeline.Where(e => e.GetProperty("actor").GetString()!.StartsWith("staff:", StringComparison.Ordinal)).ToList();
        byStaff.ShouldNotBeEmpty();
        byStaff.ShouldAllBe(e => e.GetProperty("actorName").GetString() == "Olive Operations");
        timeline.Where(e => !e.GetProperty("actor").GetString()!.StartsWith("staff:", StringComparison.Ordinal))
            .ShouldAllBe(e => e.GetProperty("actorName").ValueKind == JsonValueKind.Null);
        // The timeline itself keeps the staff id only.
        (await LoadOrder(orderId)).Timeline.ShouldNotContain(e => e.Actor.Contains("Olive", StringComparison.Ordinal));
    }

    private string Today() => DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private async Task SetCreatedAt(Guid orderId, DateTimeOffset createdAt)
    {
        using var scope = api.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Orders.Where(o => o.Id == orderId)
            .ExecuteUpdateAsync(set => set.SetProperty(o => o.CreatedAt, createdAt), Ct); // test data
    }

    // The same Api and database with other bounds for a search by surname.
    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> SearchBounds(OrderSearchOptions bounds) =>
        api.WithWebHostBuilder(b => b.ConfigureServices(s => s.Configure<OrderSearchOptions>(o =>
        {
            o.SurnameMatchLimit = bounds.SurnameMatchLimit;
            o.ScanBatchSize = bounds.ScanBatchSize;
            o.MaxScannedOrders = bounds.MaxScannedOrders;
        })));

    private static async Task<HttpResponseMessage> SendTo(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, string url)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Staff());
        var response = await client.SendAsync(request, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return response;
    }

    // ASCII letters only (traveller names are), unique per call.
    private static string UniqueSurname() => "Srch" + new string([.. Guid.NewGuid().ToString("N")[..10].Select(c => (char)('a' + (c % 26)))]);

    // Every order the search finds, following the cursor.
    private async Task<List<Guid>> SearchAll(string query, int pageSize = 50, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? host = null)
    {
        List<Guid> found = [];
        string? cursor = null;
        do
        {
            var url = $"{_orders}/search?{query}&limit={pageSize}{(cursor is null ? "" : $"&cursor={cursor}")}";
            using var page = host is null ? await Send(HttpMethod.Get, url, Staff()) : await SendTo(host, url);
            page.StatusCode.ShouldBe(HttpStatusCode.OK);
            var body = await Read(page);
            found.AddRange(body.GetProperty("orders").EnumerateArray().Select(o => o.GetProperty("orderId").GetGuid()));
            cursor = body.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        return found;
    }

    private async Task<List<Guid>> QueueAll(string itemStatus)
    {
        List<Guid> found = [];
        string? cursor = null;
        do
        {
            using var page = await Send(HttpMethod.Get, $"{_orders}?itemStatus={itemStatus}&limit=50{(cursor is null ? "" : $"&cursor={cursor}")}", Staff());
            var body = await Read(page);
            found.AddRange(body.GetProperty("orders").EnumerateArray().Select(o => o.GetProperty("orderId").GetGuid()));
            cursor = body.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        return found;
    }

    // The host's warnings and above, with their event names.
    private sealed class SecurityLog : Microsoft.Extensions.Logging.ILoggerProvider, Microsoft.Extensions.Logging.ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

        public System.Collections.Concurrent.ConcurrentQueue<string> Events { get; } = new();

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Enqueue(formatter(state, exception));
            if (eventId.Name is { } name)
            {
                Events.Enqueue(name);
            }
        }

        public void Dispose()
        {
        }
    }

    // ---------- Helpers ----------

    private static string Staff() => TestStaffTokens.For(TestStaffTokens.Operations);

    // The Worker issues the tickets of flights confirmed outside checkout once booking is well past (ADR 0036).
    private async Task IssueTickets()
    {
        api.Clock.Advance(TimeSpan.FromMinutes(6));
        var schedule = api.Services.GetServices<BackgroundJobSchedule>().Single(s => s.Name == WatchTicketingJob.Name);
        using var scope = api.Services.CreateScope();
        await ((IBackgroundJob)scope.ServiceProvider.GetRequiredService(schedule.JobType)).RunOnceAsync(Ct);
    }

    private Task<HttpResponseMessage> Check(Guid orderId, Guid itemId, string reason) =>
        Send(HttpMethod.Post, $"{_orders}/{orderId}/items/{itemId}/review-checks", Staff(), new { reason });

    private async Task<HttpResponseMessage> ManualReviewQueue() => await Send(HttpMethod.Get, $"{_orders}?itemStatus=ManualReview&limit=50", Staff());

    private static async Task<List<Guid>> ReadAll(Task<HttpResponseMessage> response)
    {
        using var page = await response;
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        return [.. (await Read(page)).GetProperty("orders").EnumerateArray().Select(o => o.GetProperty("orderId").GetGuid())];
    }

    // A booked checkout whose outcome was unknown, then put in manual review (as reconciliation does after its limit).
    // seenBooking: the "provider:locator" of a supplier booking seen not as agreed (a mismatch), as booking records it.
    private async Task<Guid> OrderInReview(string surname, string? seenBooking = null)
    {
        var orderId = await PendingOrder(surname);
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        var order = await db.Orders.Include(o => o.Items).Include(o => o.Timeline).SingleAsync(o => o.Id == orderId, Ct);
        order.RequireManualReview(order.Items[0].Id, seenBooking is null ? "Booking still unknown after its limit (test)" : "Not as agreed (test)",
            new TransitionContext(api.Clock.GetUtcNow(), "system:test"), seenBooking).IsSuccess.ShouldBeTrue();
        await db.SaveChangesAsync(Ct);
        return orderId;
    }

    // F-28: a booking the supplier made (its answer was lost), concluded not booked meanwhile (and the hold released, or
    // not yet), then found at the supplier, as booking records it (ADR 0040).
    private async Task<(Guid OrderId, Guid ItemId)> LateBooking(bool released)
    {
        var orderId = await PendingOrder(MockBookingScenarios.TimeoutBookedFamilyName);
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        var order = await db.Orders.Include(o => o.Items).Include(o => o.Timeline).SingleAsync(o => o.Id == orderId, Ct);
        var item = order.Items[0];
        var context = new TransitionContext(api.Clock.GetUtcNow(), "system:test");
        order.Fail(item.Id, "Not found after the consistency window (test)", context).IsSuccess.ShouldBeTrue();
        if (released)
        {
            order.SettlePayment(context).ShouldNotBeNull();
        }

        var found = await scope.ServiceProvider.GetRequiredService<Modules.Flights.Contracts.IFlightBookings>()
            .ReconcileAsync(item.SelectedOfferId, order.CustomerId, item.Id.ToString(), item.SupplierPrice, Ct);
        found.Status.ShouldBe(Modules.Flights.Contracts.FlightBookingStatus.Booked);
        order.FoundBookedAfterFailure(item.Id, found.ProviderId!, found.Locator!, TicketingStatus.Pending, found.TicketNumbers, context).IsSuccess.ShouldBeTrue();
        await db.SaveChangesAsync(Ct);
        return (orderId, item.Id);
    }

    // A checkout whose supplier answer was lost: the item is PendingConfirmation.
    private async Task<Guid> PendingOrder(string surname)
    {
        var (orderId, status) = await CheckoutOrder(surname);
        status.ShouldBe(HttpStatusCode.Accepted); // pending: the supplier's answer was lost
        return orderId;
    }

    // A flight checkout for one adult with this surname (a mock scenario name, or any other name for a plain booking).
    // Not "Ada": those letters are hexadecimal, so a random id in the response could contain them by chance.
    private const string _searchedGivenName = "Grizelda";

    private async Task<(Guid OrderId, HttpStatusCode Checkout)> CheckoutOrder(string surname)
    {
        var token = TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow);
        using var client = api.CreateClient();
        var departure = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(30).ToString("yyyy-MM-dd");
        using var search = await client.PostAsJsonAsync("/api/v1/flights/searches", new { origin = "LHR", destination = "JFK", departureDate = departure }, Ct);
        var found = await Read(search);
        using var select = await Send(HttpMethod.Post, "/api/v1/flights/selected-offers", token,
            new { searchId = found.GetProperty("searchId").GetGuid(), offerId = found.GetProperty("offers")[0].GetProperty("offerId").GetGuid() });
        var selected = (await Read(select)).GetProperty("selectedOfferId").GetGuid();
        (await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selected}/revalidations", token)).Dispose();
        using var created = await Send(HttpMethod.Post, "/api/v1/orders", token, new { selectedOfferId = selected }, $"order-{Guid.NewGuid():N}");
        var orderId = (await Read(created)).GetProperty("orderId").GetGuid();
        (await Send(HttpMethod.Put, $"/api/v1/orders/{orderId}/travellers", token, new
        {
            contact = new { email = "ada@example.com", phone = "+447700900123" },
            travellers = new[] { new { type = "Adult", givenNames = _searchedGivenName, surname, dateOfBirth = "1990-12-10", gender = "Female" } },
        })).Dispose();
        using var checkout = await Send(HttpMethod.Post, $"/api/v1/orders/{orderId}/checkout", token, new { paymentMethodToken = MockPaymentMethods.Approved }, $"pay-{Guid.NewGuid():N}");
        return (orderId, checkout.StatusCode);
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string url, string? token, object? body = null, string? key = null)
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request, Ct);
    }

    private async Task<Order> LoadOrder(Guid orderId)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Orders.AsNoTracking()
            .Include(o => o.Items).Include(o => o.Timeline).AsSplitQuery().SingleAsync(o => o.Id == orderId, Ct);
    }

    private async Task<int> CountOutbox(Guid orderId, string eventName)
    {
        using var scope = api.Services.CreateScope();
        var id = orderId.ToString();
        return await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<OutboxMessage>()
            .CountAsync(m => m.Type.EndsWith(eventName) && m.Payload.Contains(id), Ct);
    }

    private async Task<List<AuditEntry>> AuditEntries(Guid itemId)
    {
        using var scope = api.Services.CreateScope();
        var target = $"order-item:{itemId}";
        return await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Set<AuditEntry>().AsNoTracking()
            .Where(a => a.Target == target).OrderBy(a => a.Id).ToListAsync(Ct);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<(HttpStatusCode, string?)> Problem(HttpResponseMessage response) =>
        (response.StatusCode, (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Type);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
