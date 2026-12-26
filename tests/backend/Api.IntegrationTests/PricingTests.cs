using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Background;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.Integrations.Payments.Mock;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Domain;
using TravelBooking.Modules.Orders.Infrastructure;
using TravelBooking.Modules.Payments.Application;
using TravelBooking.Modules.Payments.Domain;
using TravelBooking.Modules.Payments.Infrastructure;
using TravelBooking.Modules.Pricing.Infrastructure;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// Markup and service-fee rules (ADR 0038), over HTTP with a real SQL Server, the mock supplier and the mock payment
/// provider: staff propose and a different person approves (maker-checker, audited); an approved rule applies at once to
/// search, selection and checkout; the supplier is sent its net price while the customer is charged the total (F-08); a
/// rule approved mid-journey is a price change the customer accepts first (F-05); customers never see the net price or
/// the markup. Each test prices its own route, so the rules of one never reach another.
/// </summary>
public sealed class PricingTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _changes = "/api/admin/v1/pricing/changes";
    private const string _rules = "/api/admin/v1/pricing/rules";

    // ---------- Maker-checker ----------

    [Fact]
    public async Task A_proposal_applies_only_once_another_person_approves_it_and_every_step_is_audited()
    {
        var change = await Propose(Commercial(), Flight("LHR", "MAD", markupPercent: "5"));
        (await ActiveRule("LHR", "MAD")).ShouldBeNull(); // only proposed

        using var self = await Decide(Commercial(), change, approve: true);
        self.StatusCode.ShouldBe(HttpStatusCode.Forbidden); // Commercial may not approve at all
        using var approved = await Decide(Finance(), change, approve: true);
        (await Read(approved)).GetProperty("status").GetString().ShouldBe("Approved");
        (await ActiveRule("LHR", "MAD"))!.Value.GetProperty("version").GetInt32().ShouldBe(1);

        var rejected = await Propose(Commercial(), Flight("LHR", "MAD", markupPercent: "6", kind: "Update", ruleId: RuleIdOf(await ActiveRule("LHR", "MAD")), baseVersion: 1));
        (await Decide(Finance(), rejected, approve: false)).Dispose();
        var withdrawn = await Propose(Commercial(), Flight("LHR", "MAD", markupPercent: "7", kind: "Update", ruleId: RuleIdOf(await ActiveRule("LHR", "MAD")), baseVersion: 1));
        using var notTheirs = await Send(HttpMethod.Post, $"{_changes}/{withdrawn}/withdrawal", Admin(), new { reason = "TICKET-1" });
        (await Problem(notTheirs)).ShouldBe((HttpStatusCode.Forbidden, "withdrawal-only"));
        using var withdrawal = await Send(HttpMethod.Post, $"{_changes}/{withdrawn}/withdrawal", Commercial(), new { reason = "TICKET-1" });
        (await Read(withdrawal)).GetProperty("status").GetString().ShouldBe("Withdrawn");

        decimal.Parse((await ActiveRule("LHR", "MAD"))!.Value.GetProperty("terms").GetProperty("markupPercent").GetString()!, CultureInfo.InvariantCulture)
            .ShouldBe(5m); // still the approved terms
        var audit = await Audit(change, rejected, withdrawn);
        audit.Select(a => a.Action).ShouldBe(
            ["pricing.change.propose", "pricing.change.approve", "pricing.change.propose", "pricing.change.reject", "pricing.change.propose", "pricing.change.withdraw"]);
        audit.ShouldAllBe(a => a.Actor.StartsWith("staff:"));
    }

    [Fact]
    public async Task F67_nobody_approves_their_own_change_and_nothing_is_applied()
    {
        var change = await Propose(Admin(), Flight("LHR", "LIS", markupPercent: "5"));

        using var approve = await Decide(Admin(), change, approve: true);
        using var reject = await Decide(Admin(), change, approve: false);

        (await Problem(approve)).ShouldBe((HttpStatusCode.Forbidden, "self-approval-not-allowed"));
        (await Problem(reject)).ShouldBe((HttpStatusCode.Forbidden, "self-approval-not-allowed"));
        (await ActiveRule("LHR", "LIS")).ShouldBeNull();
        (await ChangeStatus(change)).ShouldBe("Pending");
        (await Audit(change)).Select(a => a.Action).ShouldBe(["pricing.change.propose"]); // refusals are security events, not audited actions
    }

    [Fact]
    public async Task A_replayed_proposal_returns_the_same_change_and_the_same_key_for_another_one_is_a_conflict()
    {
        var key = $"pricing-{Guid.NewGuid():N}";
        using var first = await Send(HttpMethod.Post, _changes, Commercial(), Flight("LHR", "OPO", markupPercent: "5"), key);
        using var replay = await Send(HttpMethod.Post, _changes, Commercial(), Flight("LHR", "OPO", markupPercent: "5"), key);
        using var other = await Send(HttpMethod.Post, _changes, Commercial(), Flight("LHR", "OPO", markupPercent: "9"), key);
        using var noKey = await Send(HttpMethod.Post, _changes, Commercial(), Flight("LHR", "FAO", markupPercent: "5"));

        (first.StatusCode, replay.StatusCode).ShouldBe((HttpStatusCode.Created, HttpStatusCode.OK));
        (await Read(replay)).GetProperty("changeId").GetGuid().ShouldBe((await Read(first)).GetProperty("changeId").GetGuid());
        (await Problem(other)).ShouldBe((HttpStatusCode.Conflict, "idempotency-conflict"));
        (await Problem(noKey)).ShouldBe((HttpStatusCode.BadRequest, "invalid-request"));
    }

    [Fact]
    public async Task F39_parallel_proposals_for_one_scope_leave_one_pending_and_parallel_approvals_apply_it_once()
    {
        var proposals = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            Send(HttpMethod.Post, _changes, Commercial(), Flight("LHR", "BCN", markupPercent: "5"), $"pricing-{Guid.NewGuid():N}")));
        proposals.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        foreach (var refused in proposals.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            (await Problem(refused)).ShouldBe((HttpStatusCode.Conflict, "pricing-change-pending"));
        }

        var change = (await Read(proposals.Single(r => r.StatusCode == HttpStatusCode.Created))).GetProperty("changeId").GetGuid();
        var decisions = await Task.WhenAll(new[] { Finance(), Admin(), SecondAdmin() }.Select(token => Decide(token, change, approve: true)));

        decisions.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        decisions.Where(r => r.StatusCode != HttpStatusCode.OK).ShouldAllBe(r => r.StatusCode == HttpStatusCode.Conflict);
        (await ActiveRule("LHR", "BCN"))!.Value.GetProperty("version").GetInt32().ShouldBe(1);
        (await Audit(change)).Count(a => a.Action == "pricing.change.approve").ShouldBe(1);
        foreach (var response in proposals.Concat(decisions))
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task F37_an_update_from_a_stale_version_is_refused()
    {
        await ApprovedRule(Flight("LHR", "ATH", markupPercent: "5"));
        var rule = RuleIdOf(await ActiveRule("LHR", "ATH"));
        await ApprovedRule(Flight("LHR", "ATH", markupPercent: "6", kind: "Update", ruleId: rule, baseVersion: 1));

        using var stale = await Send(HttpMethod.Post, _changes, Commercial(), Flight("LHR", "ATH", markupPercent: "7", kind: "Update", ruleId: rule, baseVersion: 1),
            $"pricing-{Guid.NewGuid():N}");

        (await Problem(stale)).ShouldBe((HttpStatusCode.Conflict, "stale-proposal"));
        (await ActiveRule("LHR", "ATH"))!.Value.GetProperty("version").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task A_proposal_past_its_approval_window_is_expired_when_a_new_one_for_its_scope_arrives()
    {
        var expired = await Propose(Commercial(), Flight("LHR", "NCE", markupPercent: "5"));
        api.Clock.Advance(TravelBooking.Modules.Pricing.Domain.PricingChange.ApprovalWindow + TimeSpan.FromMinutes(1));

        var fresh = await Propose(Commercial(), Flight("LHR", "NCE", markupPercent: "6")); // 201, not pricing-change-pending

        (await ChangeStatus(expired), await ChangeStatus(fresh)).ShouldBe(("Expired", "Pending"));
        var audit = await Audit(expired, fresh);
        audit.Where(a => a.Target == $"pricing-change:{expired}").Select(a => a.Action).ShouldBe(["pricing.change.propose", "pricing.change.expire"], ignoreOrder: true);
        audit.Single(a => a.Action == "pricing.change.expire").Actor.ShouldBe("system");
        audit.Where(a => a.Target == $"pricing-change:{fresh}").Select(a => a.Action).ShouldBe(["pricing.change.propose"]);
    }

    [Theory]
    [InlineData("markupPercent")]
    [InlineData("markupFixed")]
    [InlineData("serviceFeePerBooking")]
    [InlineData("serviceFeePerPassenger")]
    public async Task An_amount_with_a_non_ascii_digit_is_refused_as_invalid(string field)
    {
        var body = Flight("LHR", "BRU");
        body[field] = "\u0665"; // ARABIC-INDIC DIGIT FIVE: a Unicode digit, never an amount

        using var response = await Send(HttpMethod.Post, _changes, Commercial(), body, $"pricing-{Guid.NewGuid():N}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ActiveRule("LHR", "BRU")).ShouldBeNull();
    }

    // ---------- Permissions ----------

    [Theory]
    [InlineData("GET", _rules)]
    [InlineData("GET", _changes)]
    [InlineData("POST", _changes)]
    [InlineData("POST", _changes + "/9f3c1f0e-5d3b-4a55-9f86-2f6d3a0b1c11/decisions")]
    [InlineData("POST", _changes + "/9f3c1f0e-5d3b-4a55-9f86-2f6d3a0b1c11/withdrawal")]
    public async Task Only_staff_with_the_pricing_permissions_reach_the_pricing_routes(string method, string url)
    {
        var body = method == "POST" ? Flight("ZRH", "GVA", markupPercent: "1", approve: true) : null;

        using var anonymous = await Send(new HttpMethod(method), url, null, body);
        using var customer = await Send(new HttpMethod(method), url, TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow), body);
        using var withoutMfa = await Send(new HttpMethod(method), url, TestStaffTokens.For(TestStaffTokens.Administrator, mfa: false), body);
        (anonymous.StatusCode, customer.StatusCode, withoutMfa.StatusCode).ShouldBe((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized));

        foreach (var account in new[] { TestStaffTokens.Operations, TestStaffTokens.Privacy, TestStaffTokens.Legal, TestStaffTokens.Unassigned })
        {
            using var refused = await Send(new HttpMethod(method), url, TestStaffTokens.For(account), body);
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        // Read: Commercial and Finance. Propose and withdraw: Commercial only. Decide: Finance only. Administrators: all.
        var decides = url.EndsWith("/decisions", StringComparison.Ordinal);
        var proposes = method == "POST" && !decides;
        using var commercial = await Send(new HttpMethod(method), url, Commercial(), body, $"pricing-{Guid.NewGuid():N}");
        using var finance = await Send(new HttpMethod(method), url, Finance(), body, $"pricing-{Guid.NewGuid():N}");
        (commercial.StatusCode == HttpStatusCode.Forbidden).ShouldBe(decides);
        (finance.StatusCode == HttpStatusCode.Forbidden).ShouldBe(proposes);
        using var admin = await Send(new HttpMethod(method), url, Admin(), body, $"pricing-{Guid.NewGuid():N}");
        admin.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);
    }

    // ---------- Customer prices ----------

    [Fact]
    public async Task F08_a_marked_up_flight_is_booked_at_the_supplier_net_price_and_charged_the_customer_total()
    {
        await ApprovedRule(Flight("LHR", "JFK", markupPercent: "10", markupFixed: "2", serviceFeePerBooking: "5"));
        var token = Token();

        var (order, offer) = await ReadyOrder(token, "LHR", "JFK");
        using var checkout = await Checkout(token, order);

        checkout.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await Read(checkout);
        body.GetProperty("outcome").GetString().ShouldBe("Booked"); // the mock supplier books only at its own (net) price
        var item = body.GetProperty("order").GetProperty("items")[0];
        var breakdown = item.GetProperty("priceBreakdown");
        Amount(breakdown.GetProperty("serviceFee")).ShouldBe(5m);
        Amount(breakdown.GetProperty("total")).ShouldBe(Amount(item.GetProperty("agreedPrice")));
        (Amount(breakdown.GetProperty("fare")) + 5m).ShouldBe(Amount(breakdown.GetProperty("total")));
        Amount(item.GetProperty("agreedPrice")).ShouldBe(Amount(offer.GetProperty("totalPrice")));

        // Operations see how the price is made up; the supplier got its net price, the customer pays the total.
        using var detail = await Send(HttpMethod.Get, $"/api/admin/v1/orders/{order}", TestStaffTokens.For(TestStaffTokens.Operations));
        var price = (await Read(detail)).GetProperty("order").GetProperty("items")[0].GetProperty("price");
        var (supplier, markup, fee, total) = (Amount(price.GetProperty("supplierPrice")), Amount(price.GetProperty("markup")), Amount(price.GetProperty("serviceFee")),
            Amount(price.GetProperty("total")));
        markup.ShouldBe(Math.Round(supplier * 0.10m + 2m, 3, MidpointRounding.AwayFromZero)); // TND: 3 decimals
        (fee, total).ShouldBe((5m, supplier + markup + fee));
        price.GetProperty("pricingRuleVersion").GetInt32().ShouldBe(1);

        await Run("orders.outbox");
        await Run(ReconcilePaymentAttemptsJob.Name);
        var payment = await PaymentOf(order);
        (payment.Status, payment.Amount.Amount, payment.CaptureAmount?.Amount).ShouldBe((PaymentAttemptStatus.Captured, total, (decimal?)total));
    }

    [Fact]
    public async Task Customer_responses_never_show_the_net_price_or_the_markup()
    {
        await ApprovedRule(Flight("LHR", "DXB", markupPercent: "8", serviceFeePerBooking: "4"));
        var token = Token();

        var (order, offer) = await ReadyOrder(token, "LHR", "DXB");
        using var mine = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", token);
        using var list = await Send(HttpMethod.Get, "/api/v1/orders", token);
        using var detail = await Send(HttpMethod.Get, $"/api/admin/v1/orders/{order}", TestStaffTokens.For(TestStaffTokens.Operations));
        var supplier = Amount((await Read(detail)).GetProperty("order").GetProperty("items")[0].GetProperty("price").GetProperty("supplierPrice"));

        foreach (var text in new[] { offer.GetRawText(), await mine.Content.ReadAsStringAsync(Ct), await list.Content.ReadAsStringAsync(Ct) })
        {
            text.ShouldNotContain("markup", Case.Insensitive);
            text.ShouldNotContain("supplierPrice", Case.Insensitive);
            text.ShouldNotContain($"\"{supplier.ToString(CultureInfo.InvariantCulture)}\""); // the net amount itself
        }

        Amount(offer.GetProperty("serviceFee")).ShouldBe(4m);
    }

    [Fact]
    public async Task F05_a_rule_approved_between_selection_and_payment_is_a_price_change_accepted_before_anything_is_authorized()
    {
        var token = Token();
        var (order, _) = await ReadyOrder(token, "LHR", "CDG");
        using var before = await Send(HttpMethod.Get, $"/api/v1/orders/{order}", token);
        var agreed = Amount((await Read(before)).GetProperty("items")[0].GetProperty("agreedPrice"));

        await ApprovedRule(Flight("LHR", "CDG", serviceFeePerBooking: "7"));
        using var changed = await Checkout(token, order);

        (await Problem(changed)).ShouldBe((HttpStatusCode.UnprocessableEntity, "price-changed"));
        (await CountPayments(order)).ShouldBe(0); // nothing authorized at the old or the new price

        var selected = await SelectionOf(order);
        using var revalidated = await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selected}/revalidations", token);
        var problem = await Read(revalidated);
        (revalidated.StatusCode, problem.GetProperty("type").GetString()).ShouldBe((HttpStatusCode.UnprocessableEntity, "price-changed"));
        (Amount(problem.GetProperty("previousServiceFee")), Amount(problem.GetProperty("newServiceFee"))).ShouldBe((0m, 7m));
        (Amount(problem.GetProperty("previousTotalPrice")), Amount(problem.GetProperty("newTotalPrice"))).ShouldBe((agreed, agreed + 7m));

        using var accepted = await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selected}/price-acceptances", token,
            new { priceQuoteId = problem.GetProperty("priceQuoteId").GetGuid() });
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var paid = await Checkout(token, order);

        (await Read(paid)).GetProperty("outcome").GetString().ShouldBe("Booked");
        (await PaymentOf(order)).Amount.Amount.ShouldBe(agreed + 7m);
    }

    // ---------- F-06: the pricing rules cannot be read ----------

    [Fact]
    public async Task F06_flight_selection_fails_closed_and_stores_nothing_when_the_pricing_rules_cannot_be_read()
    {
        var token = Token();
        var (searchId, offerId) = await FlightSearch("LHR", "MXP");

        using (Unpriceable())
        {
            using var select = await Send(HttpMethod.Post, "/api/v1/flights/selected-offers", token, new { searchId, offerId });
            (await Problem(select)).ShouldBe((HttpStatusCode.ServiceUnavailable, "try-again"));
        }

        (await api.CountSelections(searchId)).ShouldBe(0);
    }

    [Fact]
    public async Task F06_flight_revalidation_fails_closed_and_changes_nothing_when_the_pricing_rules_cannot_be_read()
    {
        var token = Token();
        var (searchId, offerId) = await FlightSearch("LHR", "VCE");
        using var select = await Send(HttpMethod.Post, "/api/v1/flights/selected-offers", token, new { searchId, offerId });
        var selected = (await Read(select)).GetProperty("selectedOfferId").GetGuid();

        using (Unpriceable())
        {
            using var revalidated = await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selected}/revalidations", token);
            (await Problem(revalidated)).ShouldBe((HttpStatusCode.ServiceUnavailable, "try-again"));
        }

        using var scope = api.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<TravelBooking.Modules.Flights.Infrastructure.FlightsDbContext>().SelectedOffers.AsNoTracking()
            .SingleAsync(o => o.Id == selected, Ct)).RevalidatedAt.ShouldBeNull(); // never confirmed at a price without our charges
    }

    [Fact]
    public async Task F06_checkout_fails_closed_and_authorizes_nothing_when_the_pricing_rules_cannot_be_read()
    {
        var token = Token();
        var (order, _) = await ReadyOrder(token, "LHR", "NAP");

        using (Unpriceable())
        {
            using var checkout = await Checkout(token, order);
            (await Problem(checkout)).ShouldBe((HttpStatusCode.ServiceUnavailable, "try-again"));
        }

        (await CountPayments(order)).ShouldBe(0);
    }

    [Fact]
    public async Task F06_hotel_search_and_selection_fail_closed_and_store_nothing_when_the_pricing_rules_cannot_be_read()
    {
        var checkIn = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(40);
        var hotelSearch = new { destination = "PAR", checkIn = checkIn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), checkOut = checkIn.AddDays(3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), adults = 2, childAges = Array.Empty<int>() };
        using var found = await Send(HttpMethod.Post, "/api/v1/hotels/searches", null, hotelSearch);
        found.StatusCode.ShouldBe(HttpStatusCode.OK, await found.Content.ReadAsStringAsync(Ct));
        var result = await Read(found);
        var searchId = result.GetProperty("searchId").GetGuid();

        using (Unpriceable())
        {
            using var search = await Send(HttpMethod.Post, "/api/v1/hotels/searches", null, hotelSearch);
            (await Problem(search)).ShouldBe((HttpStatusCode.ServiceUnavailable, "try-again"));
            using var select = await Send(HttpMethod.Post, "/api/v1/hotels/selected-offers", Token(),
                new { searchId, offerId = result.GetProperty("offers")[0].GetProperty("offerId").GetGuid() });
            (await Problem(select)).ShouldBe((HttpStatusCode.ServiceUnavailable, "try-again"));
        }

        using var scope = api.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<TravelBooking.Modules.Hotels.Infrastructure.HotelsDbContext>().Selections
            .CountAsync(s => s.SearchId == searchId, Ct)).ShouldBe(0);
    }

    // The pricing rules unreadable until disposed (the tests of this class run one at a time).
    private PricingOutage Unpriceable()
    {
        api.PricingUnavailable = true;
        return new PricingOutage(api);
    }

    private sealed class PricingOutage(SqlApiFactory api) : IDisposable
    {
        public void Dispose() => api.PricingUnavailable = false;
    }

    private async Task<(Guid SearchId, Guid OfferId)> FlightSearch(string origin, string destination)
    {
        using var client = api.CreateClient();
        var departure = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var search = await client.PostAsJsonAsync("/api/v1/flights/searches", new { origin, destination, departureDate = departure }, Ct);
        search.StatusCode.ShouldBe(HttpStatusCode.OK, await search.Content.ReadAsStringAsync(Ct));
        var found = await Read(search);
        return (found.GetProperty("searchId").GetGuid(), found.GetProperty("offers")[0].GetProperty("offerId").GetGuid());
    }

    // ---------- Order price storage (AddItemPriceBreakdown) ----------

    [Fact]
    public async Task An_order_price_make_up_round_trips_and_the_database_refuses_one_that_does_not_add_up()
    {
        await using var db = await FreshOrdersDatabase();
        var order = PricedOrder(ItemPrice.Of(Tnd(240.125m), Tnd(18.5m), Tnd(12m), Guid.NewGuid(), 2));
        (await new SqlOrderStore(db).TryAddAsync(order, Ct)).ShouldBeTrue();

        await using (var read = OrdersContext(db.Database.GetConnectionString()!))
        {
            var item = (await read.Orders.AsNoTracking().Include(o => o.Items).SingleAsync(o => o.Id == order.Id, Ct)).Items[0];
            item.Price.ShouldBe(order.Items[0].Price);
            item.AgreedPrice.ShouldBe(Tnd(270.625m));
        }

        var id = order.Items[0].Id;
        foreach (var broken in new[]
        {
            "UPDATE [orders].[FlightOrderItems] SET [MarkupAmount] = [MarkupAmount] + 1 WHERE [Id] = @id", // no longer adds up
            "UPDATE [orders].[FlightOrderItems] SET [MarkupAmount] = -1, [SupplierPriceAmount] = [SupplierPriceAmount] + 19.5 WHERE [Id] = @id", // adds up, negative markup
            "UPDATE [orders].[FlightOrderItems] SET [ServiceFeeAmount] = -1, [SupplierPriceAmount] = [SupplierPriceAmount] + 13 WHERE [Id] = @id",
        })
        {
            var refused = await Should.ThrowAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(broken, [new SqlParameter("@id", id)], Ct));
            refused.Message.ShouldContain("CK_FlightOrderItems_PriceBreakdown");
        }
    }

    [Fact]
    public async Task Items_from_before_the_breakdown_are_backfilled_with_their_agreed_price_as_the_supplier_price_and_no_charges()
    {
        await using var db = await FreshOrdersDatabase();
        var order = PricedOrder(ItemPrice.WithoutCharges(Tnd(199.5m)));
        (await new SqlOrderStore(db).TryAddAsync(order, Ct)).ShouldBeTrue();
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync("20261223085454_AddStaffFlightCancellation", Ct); // the row as it was before ADR 0038
        await db.Database.ExecuteSqlRawAsync("UPDATE [orders].[FlightOrderItems] SET [AgreedAmount] = 210.25", Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);

        await using var read = OrdersContext(db.Database.GetConnectionString()!);
        var item = (await read.Orders.AsNoTracking().Include(o => o.Items).SingleAsync(o => o.Id == order.Id, Ct)).Items[0];
        (item.SupplierPrice, item.Markup, item.ServiceFee, item.PricingRuleId).ShouldBe((Tnd(210.25m), Tnd(0m), Tnd(0m), (Guid?)null));
    }

    private static Money Tnd(decimal amount) => new(amount, new CurrencyCode("TND"));

    private static Order PricedOrder(ItemPrice price) =>
        Order.CreateForFlight($"cust-{Guid.NewGuid():N}", $"order-{Guid.NewGuid():N}", Guid.NewGuid(), price, DateTimeOffset.UtcNow.AddMinutes(30), null,
            new TransitionContext(DateTimeOffset.UtcNow, "customer:test", "test-trace"));

    // A database of its own on the test server, migrated to the latest Orders migration (never the shared one).
    private async Task<OrdersDbContext> FreshOrdersDatabase()
    {
        var connection = new SqlConnectionStringBuilder(api.ConnectionString) { InitialCatalog = $"orders_{Guid.NewGuid():N}" }.ConnectionString;
        var db = OrdersContext(connection);
        await db.Database.MigrateAsync(Ct);
        return db;
    }

    private static OrdersDbContext OrdersContext(string connection) =>
        new(new DbContextOptionsBuilder<OrdersDbContext>()
            .UseSqlServer(connection, sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", OrdersDbContext.Schema))
            .Options);

    // ---------- Helpers ----------

    private static string Admin() => TestStaffTokens.For(TestStaffTokens.Administrator);

    private static string SecondAdmin() => TestStaffTokens.For(TestStaffTokens.SecondAdministrator);

    private static string Commercial() => TestStaffTokens.For(TestStaffTokens.Commercial);

    private static string Finance() => TestStaffTokens.For(TestStaffTokens.Finance);

    private static string Token() => TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow);

    // A flight rule for one route in TND (the mock supplier's currency), as a proposal or a decision body.
    private static Dictionary<string, object?> Flight(
        string origin, string destination, string markupPercent = "0", string markupFixed = "0", string serviceFeePerBooking = "0", string kind = "Create",
        Guid? ruleId = null, int? baseVersion = null, bool? approve = null) => new()
        {
            ["kind"] = kind,
            ["ruleId"] = ruleId,
            ["baseVersion"] = baseVersion,
            ["product"] = "Flight",
            ["currency"] = "TND",
            ["origin"] = origin,
            ["destination"] = destination,
            ["markupPercent"] = markupPercent,
            ["markupFixed"] = markupFixed,
            ["serviceFeePerBooking"] = serviceFeePerBooking,
            ["serviceFeePerPassenger"] = "0",
            ["reason"] = "TICKET-900",
            ["approve"] = approve,
        };

    private async Task<Guid> Propose(string token, object body)
    {
        using var response = await Send(HttpMethod.Post, _changes, token, body, $"pricing-{Guid.NewGuid():N}");
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await Read(response)).GetProperty("changeId").GetGuid();
    }

    private Task<HttpResponseMessage> Decide(string token, Guid change, bool approve) =>
        Send(HttpMethod.Post, $"{_changes}/{change}/decisions", token, new { approve, reason = "TICKET-901" });

    // Proposed by Commercial, approved by Finance: in force at once.
    private async Task ApprovedRule(object body)
    {
        using var approved = await Decide(Finance(), await Propose(Commercial(), body), approve: true);
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync(Ct));
    }

    private async Task<JsonElement?> ActiveRule(string origin, string destination)
    {
        using var response = await Send(HttpMethod.Get, $"{_rules}?product=Flight&currency=TND&limit=100", Finance());
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await Read(response)).GetProperty("rules").EnumerateArray()
            .Where(r => r.GetProperty("origin").GetString() == origin && r.GetProperty("destination").GetString() == destination)
            .Select(r => (JsonElement?)r).SingleOrDefault();
    }

    private static Guid RuleIdOf(JsonElement? rule) => rule!.Value.GetProperty("ruleId").GetGuid();

    private async Task<string?> ChangeStatus(Guid change)
    {
        using var scope = api.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<PricingDbContext>().Set<TravelBooking.Modules.Pricing.Domain.PricingChange>().AsNoTracking()
            .SingleAsync(c => c.Id == change, Ct)).Status.ToString();
    }

    private async Task<List<AuditEntry>> Audit(params Guid[] changes)
    {
        using var scope = api.Services.CreateScope();
        var targets = changes.Select(c => $"pricing-change:{c}").ToList();
        return await scope.ServiceProvider.GetRequiredService<PricingDbContext>().Set<AuditEntry>().AsNoTracking()
            .Where(a => targets.Contains(a.Target)).OrderBy(a => a.Id).ToListAsync(Ct);
    }

    // Search the route, select its first offer, revalidate, order, and give one adult with the contact: ready to pay.
    private async Task<(Guid Order, JsonElement Offer)> ReadyOrder(string token, string origin, string destination)
    {
        using var client = api.CreateClient();
        var departure = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var search = await client.PostAsJsonAsync("/api/v1/flights/searches", new { origin, destination, departureDate = departure }, Ct);
        search.StatusCode.ShouldBe(HttpStatusCode.OK, await search.Content.ReadAsStringAsync(Ct));
        var found = await Read(search);
        var offer = found.GetProperty("offers")[0];

        using var select = await Send(HttpMethod.Post, "/api/v1/flights/selected-offers", token,
            new { searchId = found.GetProperty("searchId").GetGuid(), offerId = offer.GetProperty("offerId").GetGuid() });
        var selected = (await Read(select)).GetProperty("selectedOfferId").GetGuid();
        using var revalidated = await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selected}/revalidations", token);
        revalidated.StatusCode.ShouldBe(HttpStatusCode.OK, await revalidated.Content.ReadAsStringAsync(Ct));

        using var created = await Send(HttpMethod.Post, "/api/v1/orders", token, new { selectedOfferId = selected }, $"order-{Guid.NewGuid():N}");
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var orderId = (await Read(created)).GetProperty("orderId").GetGuid();
        using var travellers = await Send(HttpMethod.Put, $"/api/v1/orders/{orderId}/travellers", token, new
        {
            contact = new { email = "ada@example.com", phone = "+447700900123" },
            travellers = new[] { new { type = "Adult", givenNames = "Ada", surname = "Lovelace", dateOfBirth = "1990-12-10", gender = "Female" } },
        });
        travellers.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (orderId, offer.Clone());
    }

    private async Task<Guid> SelectionOf(Guid order)
    {
        using var scope = api.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<TravelBooking.Modules.Orders.Infrastructure.OrdersDbContext>().Orders.AsNoTracking()
            .Include(o => o.Items).SingleAsync(o => o.Id == order, Ct)).Items[0].SelectedOfferId;
    }

    private Task<HttpResponseMessage> Checkout(string token, Guid order) =>
        Send(HttpMethod.Post, $"/api/v1/orders/{order}/checkout", token, new { paymentMethodToken = MockPaymentMethods.Approved }, $"pay-{Guid.NewGuid():N}");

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

    private async Task Run(string job)
    {
        var schedule = api.Services.GetServices<BackgroundJobSchedule>().Single(s => s.Name == job);
        using var scope = api.Services.CreateScope();
        await ((IBackgroundJob)scope.ServiceProvider.GetRequiredService(schedule.JobType)).RunOnceAsync(Ct);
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

    private static async Task<JsonElement> Read(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static async Task<(HttpStatusCode, string?)> Problem(HttpResponseMessage response) =>
        (response.StatusCode, (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Type);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
