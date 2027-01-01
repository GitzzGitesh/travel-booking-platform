using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.Integrations.Payments.Mock;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Infrastructure;
using TravelBooking.Modules.Payments.Application;
using TravelBooking.Modules.Payments.Domain;
using TravelBooking.Modules.Payments.Infrastructure;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Domain;
using TravelBooking.Modules.Pricing.Infrastructure;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// Promo codes (ADR 0054), over HTTP with a real SQL Server and the mock supplier and payment provider: maker-checker and
/// the permission matrix; one use per order, both limits under parallel orders; the discounted total is what is authorized
/// and captured; uses redeemed or given back by the Worker's events. Each test makes its own codes (F-146..F-154).
/// </summary>
public sealed class PromoCodeApiTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _codes = "/api/admin/v1/pricing/promo-codes";

    // ---------- Staff ----------

    [Fact]
    public async Task A_code_works_only_once_another_person_approved_it_and_no_longer_once_retired()
    {
        var token = Token();
        var order = await ReadyOrder(token);
        var (id, code) = await Propose(Commercial());

        (await Rejection(await Apply(token, order, code))).ShouldBe("Invalid"); // only proposed
        (await ProblemType(await Decide(Admin(), id, approve: true))).ShouldBe((HttpStatusCode.OK, null));
        (await ProblemType(await Decide(Finance(), id, approve: true))).ShouldBe((HttpStatusCode.Conflict, "already-decided"));
        using var applied = await Apply(token, order, code);
        applied.StatusCode.ShouldBe(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync(Ct));

        using var retired = await Send(HttpMethod.Post, $"{_codes}/{id}/retirement", Commercial(), new { reason = "TICKET-3" });
        (await Read(retired)).GetProperty("status").GetString().ShouldBe("Retired");
        var other = Token();
        (await Rejection(await Apply(other, await ReadyOrder(other), code))).ShouldBe("Invalid");

        using var detail = await Send(HttpMethod.Get, $"{_codes}/{id}", Finance());
        var shown = await Read(detail);
        (shown.GetProperty("promoCode").GetProperty("usesHeld").GetInt32(), shown.GetProperty("usesRedeemed").GetInt32()).ShouldBe((1, 0));
        (await Audit(id)).ShouldBe(["pricing.promo.propose", "pricing.promo.approve", "pricing.promo.retire"]);
    }

    [Fact]
    public async Task F152_nobody_approves_their_own_code_and_parallel_decisions_leave_one()
    {
        var (own, _) = await Propose(Admin());
        (await ProblemType(await Decide(Admin(), own, approve: true))).ShouldBe((HttpStatusCode.Forbidden, "self-approval-not-allowed"));
        (await ProblemType(await Send(HttpMethod.Post, $"{_codes}/{own}/withdrawal", Commercial(), new { reason = "TICKET-2" }))).ShouldBe((HttpStatusCode.Forbidden, "withdrawal-only"));

        var decisions = await Task.WhenAll(Decide(Finance(), own, approve: true), Decide(SecondAdmin(), own, approve: false));

        decisions.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        decisions.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(1);
        (await Audit(own)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_proposal_is_replayed_by_its_key_conflicts_with_another_and_is_unique_per_live_code()
    {
        var (key, code) = ($"promo-{Guid.NewGuid():N}", NewCode());
        var body = Proposal(code);
        using var first = await Send(HttpMethod.Post, _codes, Commercial(), body, key);
        using var replay = await Send(HttpMethod.Post, _codes, Commercial(), body, key);

        (first.StatusCode, replay.StatusCode).ShouldBe((HttpStatusCode.Created, HttpStatusCode.OK));
        (await Read(replay)).GetProperty("promoCodeId").GetGuid().ShouldBe((await Read(first)).GetProperty("promoCodeId").GetGuid());
        (await ProblemType(await Send(HttpMethod.Post, _codes, Commercial(), Proposal(code, value: "11"), key))).ShouldBe((HttpStatusCode.Conflict, "idempotency-conflict"));
        (await ProblemType(await Send(HttpMethod.Post, _codes, Commercial(), body, $"promo-{Guid.NewGuid():N}"))).ShouldBe((HttpStatusCode.Conflict, "promo-code-exists"));
        (await ProblemType(await Send(HttpMethod.Post, _codes, Commercial(), Proposal(NewCode())))).ShouldBe((HttpStatusCode.BadRequest, "invalid-request")); // no key
        (await Send(HttpMethod.Post, _codes, Commercial(), Proposal(NewCode(), value: "100"), $"promo-{Guid.NewGuid():N}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var proposed = await Send(HttpMethod.Get, $"{_codes}?status=Proposed&limit=100", Commercial());
        (await Read(proposed)).GetProperty("promoCodes").EnumerateArray().Select(c => c.GetProperty("code").GetString()).ShouldContain(code);
        (await Send(HttpMethod.Get, $"{_codes}?status=1", Commercial())).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_lapsed_proposal_is_replaced_by_a_new_one_for_the_same_code()
    {
        var (old, code) = await Propose(Commercial());
        await Sql($"UPDATE [pricing].[PromoCodes] SET [ProposedAt] = DATEADD(day, -8, [ProposedAt]) WHERE [Id] = '{old}'");

        using var again = await Send(HttpMethod.Post, _codes, Commercial(), Proposal(code), $"promo-{Guid.NewGuid():N}");

        again.StatusCode.ShouldBe(HttpStatusCode.Created, await again.Content.ReadAsStringAsync(Ct));
        (await CodeOf(old)).Status.ShouldBe(PromoCodeStatus.Lapsed);
    }

    [Theory]
    [InlineData("GET", "")]
    [InlineData("GET", "/9f3c1f0e-5d3b-4a55-9f86-2f6d3a0b1c11")]
    [InlineData("POST", "")]
    [InlineData("POST", "/9f3c1f0e-5d3b-4a55-9f86-2f6d3a0b1c11/decisions")]
    [InlineData("POST", "/9f3c1f0e-5d3b-4a55-9f86-2f6d3a0b1c11/withdrawal")]
    [InlineData("POST", "/9f3c1f0e-5d3b-4a55-9f86-2f6d3a0b1c11/retirement")]
    public async Task Only_staff_with_the_pricing_permissions_reach_the_promo_code_routes(string method, string path)
    {
        var body = method == "POST" ? Proposal(NewCode()) : null;
        async Task<HttpStatusCode> As(string? token)
        {
            using var response = await Send(new HttpMethod(method), _codes + path, token, body, $"promo-{Guid.NewGuid():N}");
            return response.StatusCode;
        }

        foreach (var token in new[] { null, Token(), TestStaffTokens.For(TestStaffTokens.Administrator, mfa: false) })
        {
            (await As(token)).ShouldBe(HttpStatusCode.Unauthorized);
        }

        foreach (var account in new[] { TestStaffTokens.Operations, TestStaffTokens.Privacy, TestStaffTokens.Legal, TestStaffTokens.Unassigned })
        {
            (await As(TestStaffTokens.For(account))).ShouldBe(HttpStatusCode.Forbidden);
        }

        // Read: Commercial and Finance. Propose, withdraw and retire: Commercial. Decide: Finance. Administrators: all.
        var decides = path.EndsWith("/decisions", StringComparison.Ordinal);
        (await As(Commercial()) == HttpStatusCode.Forbidden).ShouldBe(decides);
        (await As(Finance()) == HttpStatusCode.Forbidden).ShouldBe(method == "POST" && !decides);
        (await As(Admin())).ShouldNotBe(HttpStatusCode.Forbidden);
    }

    // ---------- Customers ----------

    [Fact]
    public async Task The_coupon_list_names_listed_codes_only_and_only_to_the_orders_owner()
    {
        var token = Token();
        var order = await ReadyOrder(token);
        var (_, privateCode) = await Approved();
        var (listed, waiting) = (NewCode(), NewCode());
        foreach (var (code, approve) in new[] { (listed, true), (waiting, false) })
        {
            using var proposed = await Send(HttpMethod.Post, _codes, Commercial(), new
            {
                code,
                product = "Flight",
                currency = "TND",
                kind = "Percent",
                value = "10",
                listed = true,
                maxUses = 5,
                reason = "TICKET-1",
                validFrom = api.Clock.GetUtcNow().AddDays(-1),
                validUntil = api.Clock.GetUtcNow().AddDays(30),
            }, $"promo-{Guid.NewGuid():N}");
            proposed.StatusCode.ShouldBe(HttpStatusCode.Created, await proposed.Content.ReadAsStringAsync(Ct));
            if (approve)
            {
                (await Decide(Finance(), (await Read(proposed)).GetProperty("promoCodeId").GetGuid(), approve: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
            }
        }

        using var mine = await Send(HttpMethod.Get, $"/api/v1/orders/{order}/promo-offers", token);
        using var other = await Send(HttpMethod.Get, $"/api/v1/orders/{order}/promo-offers", Token());
        using var anonymous = await Send(HttpMethod.Get, $"/api/v1/orders/{order}/promo-offers", null);

        var text = await mine.Content.ReadAsStringAsync(Ct);
        mine.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        (text.Contains(privateCode, StringComparison.Ordinal), text.Contains(waiting, StringComparison.Ordinal)).ShouldBe((false, false));
        var offer = JsonDocument.Parse(text).RootElement.GetProperty("offers").EnumerateArray().Single(o => o.GetProperty("code").GetString() == listed);
        offer.GetProperty("percent").GetString().ShouldBe("10");
        decimal.Parse(offer.GetProperty("discount").GetProperty("amount").GetString()!, CultureInfo.InvariantCulture).ShouldBeGreaterThan(0);
        (await ProblemType(other)).ShouldBe((HttpStatusCode.NotFound, "order-not-found"));
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_discounted_total_is_what_is_authorized_captured_and_shown_and_the_use_is_redeemed()
    {
        var (id, code) = await Approved(value: "10");
        var token = Token();
        var order = await ReadyOrder(token);
        var full = Amount((await Order(token, order)).GetProperty("items")[0].GetProperty("agreedPrice"));

        using var applied = await Apply(token, order, $" {code.ToLowerInvariant()} ");
        var shown = await Read(applied);
        shown.GetProperty("promoCode").GetString().ShouldBe(code);
        var breakdown = shown.GetProperty("items")[0].GetProperty("priceBreakdown");
        var discount = Amount(breakdown.GetProperty("discount"));
        discount.ShouldBe(Math.Round(full * 0.10m, 3, MidpointRounding.AwayFromZero)); // TND: 3 decimals
        Amount(breakdown.GetProperty("total")).ShouldBe(full - discount);

        using var checkout = await Checkout(token, order);
        (await Read(checkout)).GetProperty("outcome").GetString().ShouldBe("Booked");
        await Run("orders.outbox");
        await Run(ReconcilePaymentAttemptsJob.Name);

        using var scope = api.Services.CreateScope();
        var payment = await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().PaymentAttempts.AsNoTracking().SingleAsync(a => a.OrderId == order, Ct);
        (payment.Status, payment.Amount.Amount, payment.CaptureAmount?.Amount).ShouldBe((PaymentAttemptStatus.Captured, full - discount, (decimal?)(full - discount)));
        (await CodeOf(id)).UsesHeld.ShouldBe(1);
        (await UsesOf(order)).ShouldBe([PromoRedemptionStatus.Redeemed]);

        using var staff = await Send(HttpMethod.Get, $"/api/admin/v1/orders/{order}", TestStaffTokens.For(TestStaffTokens.Operations));
        var price = (await Read(staff)).GetProperty("order").GetProperty("items")[0].GetProperty("price");
        (Amount(price.GetProperty("discount")), price.GetProperty("promoCode").GetString()).ShouldBe((discount, code));

        using var late = await Apply(token, order, code);
        (await ProblemType(late)).ShouldBe((HttpStatusCode.Conflict, "order-not-awaiting-payment"));
    }

    [Fact]
    public async Task F146_parallel_requests_and_two_codes_on_one_order_hold_exactly_one_use()
    {
        var ((first, firstCode), (second, secondCode)) = (await Approved(), await Approved(value: "20"));
        var token = Token();
        var order = await ReadyOrder(token);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Apply(token, order, i % 2 == 0 ? firstCode : secondCode)));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.ServiceUnavailable);
        await Run("orders.outbox");
        using var settled = await Apply(token, order, secondCode); // whatever won, asking again puts both sides right
        settled.StatusCode.ShouldBe(HttpStatusCode.OK, await settled.Content.ReadAsStringAsync(Ct));
        (await UsesOf(order)).Count(s => s is not PromoRedemptionStatus.Released).ShouldBe(1);
        ((await CodeOf(first)).UsesHeld, (await CodeOf(second)).UsesHeld).ShouldBe((0, 1));
        (await Read(settled)).GetProperty("promoCode").GetString().ShouldBe(secondCode);
    }

    [Fact]
    public async Task F147_parallel_orders_never_pass_the_total_limit_or_the_limit_per_customer()
    {
        var (single, singleCode) = await Approved(maxUses: 1);
        var tokens = Enumerable.Range(0, 4).Select(_ => Token()).ToList();
        var orders = new List<(string Token, Guid Order)>();
        foreach (var token in tokens)
        {
            orders.Add((token, await ReadyOrder(token)));
        }

        var responses = await Task.WhenAll(orders.Select(o => Apply(o.Token, o.Order, singleCode)));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        (await CodeOf(single)).UsesHeld.ShouldBe(1);

        var (shared, sharedCode) = await Approved(maxUses: 50);
        var customer = Token();
        var (one, two) = (await ReadyOrder(customer), await ReadyOrder(customer));
        var mine = await Task.WhenAll(Apply(customer, one, sharedCode), Apply(customer, two, sharedCode));

        mine.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        (await Rejection(mine.Single(r => r.StatusCode != HttpStatusCode.OK))).ShouldBe("AlreadyUsed");
        (await CodeOf(shared)).UsesHeld.ShouldBe(1);
    }

    [Fact]
    public async Task F148_removing_the_code_gives_the_use_back_and_applying_it_again_first_keeps_it()
    {
        var (id, code) = await Approved(maxUses: 1);
        var token = Token();
        var order = await ReadyOrder(token);
        (await Apply(token, order, code)).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var removed = await Send(HttpMethod.Delete, $"/api/v1/orders/{order}/promo-code", token);
        var body = await Read(removed);
        (removed.StatusCode, body.GetProperty("promoCode").ValueKind).ShouldBe((HttpStatusCode.OK, JsonValueKind.Null));
        (await Apply(token, order, code)).StatusCode.ShouldBe(HttpStatusCode.OK); // before the Worker handled the removal
        await Run("orders.outbox");
        (await CodeOf(id)).UsesHeld.ShouldBe(1);

        (await Send(HttpMethod.Delete, $"/api/v1/orders/{order}/promo-code", token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Send(HttpMethod.Delete, $"/api/v1/orders/{order}/promo-code", token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Run("orders.outbox");
        (await CodeOf(id)).UsesHeld.ShouldBe(0);
    }

    [Fact]
    public async Task F148_an_abandoned_order_gives_its_use_back_once_and_the_order_can_be_given_another()
    {
        var (id, code) = await Approved();
        var token = Token();
        var order = await ReadyOrder(token);
        (await Apply(token, order, code)).StatusCode.ShouldBe(HttpStatusCode.OK);

        for (var i = 0; i < 2; i++)
        {
            await Handle(new OrderAbandoned(Guid.NewGuid(), DateTimeOffset.UtcNow, order, null));
        }

        (await CodeOf(id)).UsesHeld.ShouldBe(0);
        (await UsesOf(order)).ShouldBe([PromoRedemptionStatus.Released]);
    }

    [Fact]
    public async Task F154_another_customers_order_is_not_found_and_nothing_is_held()
    {
        var (id, code) = await Approved();
        var order = await ReadyOrder(Token());
        var stranger = Token();

        (await ProblemType(await Apply(stranger, order, code))).ShouldBe((HttpStatusCode.NotFound, "order-not-found"));
        (await ProblemType(await Send(HttpMethod.Delete, $"/api/v1/orders/{order}/promo-code", stranger))).ShouldBe((HttpStatusCode.NotFound, "order-not-found"));
        (await Apply(null, order, code)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await Send(HttpMethod.Delete, $"/api/v1/orders/{order}/promo-code", null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await CodeOf(id)).UsesHeld.ShouldBe(0);
    }

    [Fact]
    public async Task Rejections_say_why_for_a_live_code_only()
    {
        var token = Token();
        var order = await ReadyOrder(token);
        var (_, hotels) = await Approved(product: "Hotel");
        var (_, euros) = await Approved(currency: "EUR");
        var (_, minimum) = await Approved(minimumSpend: "10000");
        var (_, whole) = await Approved(kind: "Fixed", value: "10000");
        var (_, hidden) = await Propose(Commercial(), product: "Hotel");

        (await Rejection(await Apply(token, order, hotels))).ShouldBe("ProductNotCovered");
        (await Rejection(await Apply(token, order, euros))).ShouldBe("CurrencyNotCovered");
        (await Rejection(await Apply(token, order, minimum))).ShouldBe("MinimumSpendNotMet");
        (await Rejection(await Apply(token, order, whole))).ShouldBe("CoversWholePrice");
        (await Rejection(await Apply(token, order, hidden))).ShouldBe("Invalid");
        (await Rejection(await Apply(token, order, "NO-SUCH-CODE"))).ShouldBe("Invalid");
        (await Apply(token, order, "")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_database_refuses_a_discount_that_does_not_add_up_or_has_no_code()
    {
        var (_, code) = await Approved();
        var token = Token();
        var order = await ReadyOrder(token);
        (await Apply(token, order, code)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await Should.ThrowAsync<SqlException>(() => Sql($"UPDATE [orders].[FlightOrderItems] SET [DiscountAmount] = [DiscountAmount] + 1 WHERE [OrderId] = '{order}'")))
            .Message.ShouldContain("CK_FlightOrderItems_PriceBreakdown");
        (await Should.ThrowAsync<SqlException>(() => Sql($"UPDATE [orders].[FlightOrderItems] SET [PromoCode] = NULL WHERE [OrderId] = '{order}'")))
            .Message.ShouldContain("CK_FlightOrderItems_Discount");
    }

    [Fact]
    public async Task F153_a_payment_waiting_for_the_customer_locks_the_code()
    {
        var (id, code) = await Approved();
        var token = Token();
        var order = await ReadyOrder(token);
        using var challenge = await Send(HttpMethod.Post, $"/api/v1/orders/{order}/checkout", token, new { paymentMethodToken = MockPaymentMethods.RequiresAction }, $"pay-{Guid.NewGuid():N}");
        (await Read(challenge)).GetProperty("outcome").GetString().ShouldBe("ActionRequired");

        (await ProblemType(await Apply(token, order, code))).ShouldBe((HttpStatusCode.Conflict, "payment-started"));
        (await CodeOf(id)).UsesHeld.ShouldBe(0);
    }

    // ---------- Helpers ----------

    private static string Admin() => TestStaffTokens.For(TestStaffTokens.Administrator);

    private static string SecondAdmin() => TestStaffTokens.For(TestStaffTokens.SecondAdministrator);

    private static string Commercial() => TestStaffTokens.For(TestStaffTokens.Commercial);

    private static string Finance() => TestStaffTokens.For(TestStaffTokens.Finance);

    private static string Token() => TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow);

    private static string NewCode() => $"T{Guid.NewGuid():N}"[..16].ToUpperInvariant();

    // One body for every promo code route: a proposal, a decision (approve) or a reason.
    private Dictionary<string, object?> Proposal(
        string code, string value = "10", string kind = "Percent", string product = "Flight", string currency = "TND", string? minimumSpend = null, int maxUses = 100) => new()
        {
            ["code"] = code,
            ["product"] = product,
            ["currency"] = currency,
            ["kind"] = kind,
            ["value"] = value,
            ["minimumSpend"] = minimumSpend,
            ["validFrom"] = _validFrom,
            ["validUntil"] = _validFrom.AddYears(1),
            ["maxUses"] = maxUses,
            ["reason"] = "TICKET-1",
            ["approve"] = true,
        };

    private readonly DateTimeOffset _validFrom = api.Clock.GetUtcNow().AddDays(-1);

    private async Task<(Guid Id, string Code)> Propose(
        string token, string value = "10", string kind = "Percent", string product = "Flight", string currency = "TND", string? minimumSpend = null, int maxUses = 100)
    {
        var code = NewCode();
        using var response = await Send(HttpMethod.Post, _codes, token, Proposal(code, value, kind, product, currency, minimumSpend, maxUses), $"promo-{Guid.NewGuid():N}");
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return ((await Read(response)).GetProperty("promoCodeId").GetGuid(), code);
    }

    private Task<HttpResponseMessage> Decide(string token, Guid id, bool approve) => Send(HttpMethod.Post, $"{_codes}/{id}/decisions", token, new { approve, reason = "TICKET-2" });

    private async Task<(Guid Id, string Code)> Approved(
        string value = "10", string kind = "Percent", string product = "Flight", string currency = "TND", string? minimumSpend = null, int maxUses = 100)
    {
        var proposed = await Propose(Commercial(), value, kind, product, currency, minimumSpend, maxUses);
        using var approved = await Decide(Finance(), proposed.Id, approve: true);
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync(Ct));
        return proposed;
    }

    private Task<HttpResponseMessage> Apply(string? token, Guid order, string code) => Send(HttpMethod.Put, $"/api/v1/orders/{order}/promo-code", token, new { code });

    private Task<HttpResponseMessage> Checkout(string token, Guid order) =>
        Send(HttpMethod.Post, $"/api/v1/orders/{order}/checkout", token, new { paymentMethodToken = MockPaymentMethods.Approved }, $"pay-{Guid.NewGuid():N}");

    private async Task<JsonElement> Order(string token, Guid order)
    {
        using var response = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", token);
        return await Read(response);
    }

    private async Task<PromoCode> CodeOf(Guid id)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PricingDbContext>().Set<PromoCode>().AsNoTracking().SingleAsync(c => c.Id == id, Ct);
    }

    private async Task<List<PromoRedemptionStatus>> UsesOf(Guid order)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PricingDbContext>().Set<PromoRedemption>().AsNoTracking().Where(r => r.OrderId == order).Select(r => r.Status).ToListAsync(Ct);
    }

    private async Task<List<string>> Audit(Guid id)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PricingDbContext>().Set<AuditEntry>().AsNoTracking()
            .Where(a => a.Target == $"promo-code:{id}").OrderBy(a => a.Id).Select(a => a.Action).ToListAsync(Ct);
    }

    private async Task Sql(string statement)
    {
        using var scope = api.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Database.ExecuteSqlRawAsync(statement, Ct);
    }

    private async Task Handle<TEvent>(TEvent integrationEvent)
        where TEvent : IIntegrationEvent
    {
        using var scope = api.Services.CreateScope();
        foreach (var handler in scope.ServiceProvider.GetServices<IIntegrationEventHandler<TEvent>>())
        {
            await handler.HandleAsync(integrationEvent, Ct);
        }
    }

    private async Task Run(string job)
    {
        var schedule = api.Services.GetServices<BackgroundJobSchedule>().Single(s => s.Name == job);
        using var scope = api.Services.CreateScope();
        await ((IBackgroundJob)scope.ServiceProvider.GetRequiredService(schedule.JobType)).RunOnceAsync(Ct);
    }

    // Search, select, revalidate, order, and give one adult with the contact: ready to pay.
    private async Task<Guid> ReadyOrder(string token)
    {
        var departure = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var search = await Send(HttpMethod.Post, "/api/v1/flights/searches", null, new { origin = "LHR", destination = "JFK", departureDate = departure });
        var found = await Read(search);
        using var select = await Send(HttpMethod.Post, "/api/v1/flights/selected-offers", token,
            new { searchId = found.GetProperty("searchId").GetGuid(), offerId = found.GetProperty("offers")[0].GetProperty("offerId").GetGuid() });
        var selected = (await Read(select)).GetProperty("selectedOfferId").GetGuid();
        (await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selected}/revalidations", token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var created = await Send(HttpMethod.Post, "/api/v1/orders", token, new { selectedOfferId = selected }, $"order-{Guid.NewGuid():N}");
        var order = (await Read(created)).GetProperty("orderId").GetGuid();
        (await Send(HttpMethod.Put, $"/api/v1/orders/{order}/travellers", token, new
        {
            contact = new { email = "ada@example.com", phone = "+447700900123" },
            travellers = new[] { new { type = "Adult", givenNames = "Ada", surname = "Lovelace", dateOfBirth = "1990-12-10", gender = "Female" } },
        })).StatusCode.ShouldBe(HttpStatusCode.OK);
        return order;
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

    private static decimal Amount(JsonElement money) => decimal.Parse(money.GetProperty("amount").GetString()!, CultureInfo.InvariantCulture);

    private static async Task<JsonElement> Read(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<(HttpStatusCode, string?)> ProblemType(HttpResponseMessage response) =>
        (response.StatusCode, (await Read(response)).TryGetProperty("type", out var type) ? type.GetString() : null);

    private static async Task<string?> Rejection(HttpResponseMessage response)
    {
        var problem = await Read(response);
        (response.StatusCode, problem.GetProperty("type").GetString()).ShouldBe((HttpStatusCode.UnprocessableEntity, "promo-code-rejected"));
        return problem.GetProperty("reason").GetString();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
