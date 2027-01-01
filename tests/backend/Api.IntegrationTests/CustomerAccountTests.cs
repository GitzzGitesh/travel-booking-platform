using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Customers.Application;
using TravelBooking.Modules.Customers.Domain;
using TravelBooking.Modules.Customers.Infrastructure;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// The customer's own account over HTTP with a real SQL Server (ADR 0051, CUS-21, CUS-22, CUS-29): profile, marketing
/// consent and saved travellers, for <c>me</c> only. F-125 to F-129.
/// </summary>
public sealed class CustomerAccountTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _me = "/api/v1/customers/me";
    private const string _profile = $"{_me}/profile";
    private const string _consent = $"{_me}/marketing-consent";
    private const string _travellers = $"{_me}/travellers";

    [Theory]
    [InlineData("GET", _profile)]
    [InlineData("PUT", _profile)]
    [InlineData("DELETE", _profile)]
    [InlineData("GET", _consent)]
    [InlineData("PUT", _consent)]
    [InlineData("GET", _travellers)]
    [InlineData("PUT", $"{_travellers}/6f1f0b52-6a3b-4f0e-9a41-1f6c1f2b7a10")]
    [InlineData("DELETE", $"{_travellers}/6f1f0b52-6a3b-4f0e-9a41-1f6c1f2b7a10")]
    public async Task Account_endpoints_require_sign_in(string method, string url)
    {
        using var response = await Send(api, new HttpMethod(method), url, null, new { });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_staff_token_is_not_a_customer()
    {
        using var response = await Send(HttpMethod.Get, _profile, TestStaffTokens.For(TestStaffTokens.Administrator));

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task With_the_session_a_write_without_the_csrf_header_is_refused_and_ends_the_session()
    {
        using var host = api.WithWebHostBuilder(b => b.UseSetting("Authentication:CustomerSession:DevelopmentSignIn", "true"));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = true });
        using var signIn = new HttpRequestMessage(HttpMethod.Post, "/api/v1/session/development-sign-in") { Content = JsonContent.Create(new { objectId = Guid.NewGuid().ToString("D") }) };
        signIn.Headers.Add(CustomerIdentity.CsrfHeader, "1");
        (await client.SendAsync(signIn, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetAsync(_profile, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var withHeader = new HttpRequestMessage(HttpMethod.Put, _profile) { Content = JsonContent.Create(new { displayName = "Ada" }) };
        withHeader.Headers.Add(CustomerIdentity.CsrfHeader, "1");
        (await client.SendAsync(withHeader, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var withoutHeader = await client.PutAsJsonAsync(_profile, new { displayName = "Mallory" }, Ct);

        withoutHeader.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await client.GetAsync(_profile, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized); // the refusal ended the session
    }

    [Fact]
    public async Task Customer_sees_only_own_profile_and_an_empty_one_before_saving()
    {
        var owner = Token();
        var other = Token();

        var empty = await Read(await Send(HttpMethod.Get, _profile, owner));
        using var saved = await Send(HttpMethod.Put, _profile, owner, new { displayName = "Ada", contactEmail = "ada@example.com", contactPhone = "+21620123456" });
        var mine = await Read(await Send(HttpMethod.Get, _profile, owner));
        var theirs = await Read(await Send(HttpMethod.Get, _profile, other));

        empty.GetProperty("contactEmail").ValueKind.ShouldBe(JsonValueKind.Null);
        saved.StatusCode.ShouldBe(HttpStatusCode.OK);
        (mine.GetProperty("displayName").GetString(), mine.GetProperty("contactEmail").GetString(), mine.GetProperty("contactPhone").GetString())
            .ShouldBe(("Ada", "ada@example.com", "+21620123456"));
        theirs.GetProperty("displayName").ValueKind.ShouldBe(JsonValueKind.Null);
        theirs.GetProperty("contactEmail").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Erasing_the_profile_is_idempotent_and_all_fields_null_erases_it_too()
    {
        var token = Token();
        (await Send(HttpMethod.Put, _profile, token, new { displayName = "Ada" })).Dispose();

        using var first = await Send(HttpMethod.Delete, _profile, token);
        using var second = await Send(HttpMethod.Delete, _profile, token);
        (await Send(HttpMethod.Put, _profile, token, new { contactPhone = "+21620123456" })).Dispose();
        using var allNull = await Send(HttpMethod.Put, _profile, token, new { displayName = (string?)null, contactEmail = (string?)null, contactPhone = (string?)null });

        (first.StatusCode, second.StatusCode, allNull.StatusCode).ShouldBe((HttpStatusCode.NoContent, HttpStatusCode.NoContent, HttpStatusCode.OK));
        var customerId = await CustomerId(token);
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CustomersDbContext>();
        (await db.Set<CustomerProfile>().AsNoTracking().AnyAsync(p => p.CustomerId == customerId, Ct)).ShouldBeFalse();
        (await Audit(customerId, $"customer:{customerId}")).Select(a => a.Action).ShouldBe(
            ["customer.profile.updated", "customer.profile.erased", "customer.profile.updated", "customer.profile.erased"]);
    }

    [Fact]
    public async Task F125_another_customers_saved_traveller_cannot_be_changed_or_deleted_and_nothing_is_disclosed()
    {
        var owner = Token();
        var other = Token();
        var id = Guid.NewGuid();
        // Not "Ada": those letters are hexadecimal, so the error's random trace id could contain them by chance.
        (await PutTraveller(owner, id, given: "Grizelda")).StatusCode.ShouldBe(HttpStatusCode.Created);

        using var overwrite = await PutTraveller(other, id, given: "Mallory");
        using var delete = await Send(HttpMethod.Delete, $"{_travellers}/{id}", other);
        var theirs = await Read(await Send(HttpMethod.Get, _travellers, other));

        (await Problem(overwrite)).ShouldBe((HttpStatusCode.NotFound, "saved-traveller-not-found"));
        (await Problem(delete)).ShouldBe((HttpStatusCode.NotFound, "saved-traveller-not-found"));
        (await overwrite.Content.ReadAsStringAsync(Ct)).ShouldNotContain("Grizelda", Case.Insensitive);
        theirs.GetProperty("travellers").GetArrayLength().ShouldBe(0);
        var mine = (await Read(await Send(HttpMethod.Get, _travellers, owner))).GetProperty("travellers");
        mine.GetArrayLength().ShouldBe(1);
        mine[0].GetProperty("givenNames").GetString().ShouldBe("Grizelda");
    }

    [Fact]
    public async Task F126_parallel_saves_with_the_same_id_create_one_row()
    {
        var token = Token();
        var id = Guid.NewGuid();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => PutTraveller(token, id)));
        var statuses = responses.Select(r => r.StatusCode).ToList();
        foreach (var response in responses)
        {
            response.Dispose();
        }

        statuses.Count(s => s == HttpStatusCode.Created).ShouldBe(1);
        statuses.ShouldAllBe(s => s == HttpStatusCode.Created || s == HttpStatusCode.OK);
        using var scope = api.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<CustomersDbContext>().Set<SavedTraveller>().CountAsync(t => t.Id == id, Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task F126_parallel_adds_past_the_cap_all_stay_listed_and_deletable()
    {
        var token = Token();
        for (var i = 0; i < SavedTraveller.MaxPerCustomer - 1; i++)
        {
            (await PutTraveller(token, Guid.NewGuid())).StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PutTraveller(token, Guid.NewGuid())));
        var statuses = responses.Select(r => r.StatusCode).ToList();
        foreach (var response in responses)
        {
            response.Dispose();
        }

        // The cap is checked before each add, so a race may store one more than 9; whatever is stored is listed.
        statuses.ShouldAllBe(s => s == HttpStatusCode.Created || s == HttpStatusCode.Conflict);
        statuses.ShouldContain(HttpStatusCode.Created);
        var customerId = await CustomerId(token);
        using var scope = api.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<CustomersDbContext>().Set<SavedTraveller>().AsNoTracking()
            .Where(t => t.CustomerId == customerId).Select(t => t.Id).ToListAsync(Ct);
        stored.Count.ShouldBe(SavedTraveller.MaxPerCustomer - 1 + statuses.Count(s => s == HttpStatusCode.Created));
        var listed = (await Read(await Send(HttpMethod.Get, _travellers, token))).GetProperty("travellers")
            .EnumerateArray().Select(t => t.GetProperty("travellerId").GetGuid()).ToList();
        listed.ShouldBe(stored, ignoreOrder: true);
    }

    [Fact]
    public async Task F128_parallel_identical_opt_ins_record_one_decision()
    {
        var token = Token();
        (await Send(HttpMethod.Put, _profile, token, new { contactEmail = "ada@example.com" })).Dispose();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            Send(HttpMethod.Put, _consent, token, new { optIn = true, wordingVersion = ConsentWordings.MarketingEmail.Version })));
        var statuses = responses.Select(r => r.StatusCode).ToList();
        foreach (var response in responses)
        {
            response.Dispose();
        }

        statuses.ShouldAllBe(s => s == HttpStatusCode.OK);
        var customerId = await CustomerId(token);
        using var scope = api.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<CustomersDbContext>().Set<MarketingConsentRecord>().AsNoTracking()
            .Where(c => c.CustomerId == customerId).Select(c => c.Sequence).ToListAsync(Ct)).ShouldBe([1]);
    }

    [Fact]
    public async Task Up_to_nine_saved_travellers_newest_first_and_the_tenth_is_refused()
    {
        var token = Token();
        for (var i = 0; i < SavedTraveller.MaxPerCustomer; i++)
        {
            api.Clock.Advance(TimeSpan.FromSeconds(1));
            (await PutTraveller(token, Guid.NewGuid(), given: $"Ada{(char)('a' + i)}")).StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        using var tenth = await PutTraveller(token, Guid.NewGuid());
        var list = await Read(await Send(HttpMethod.Get, _travellers, token));

        (await Problem(tenth)).ShouldBe((HttpStatusCode.Conflict, "saved-traveller-limit"));
        list.GetProperty("travellers").GetArrayLength().ShouldBe(SavedTraveller.MaxPerCustomer);
        list.GetProperty("travellers")[0].GetProperty("givenNames").GetString().ShouldBe("Adai"); // the newest
        list.GetProperty("consentWording").GetProperty("version").GetString().ShouldBe(ConsentWordings.SavedTraveller.Version);
    }

    [Fact]
    public async Task F127_an_opt_in_against_an_outdated_wording_is_409_and_records_nothing_while_withdrawal_is_always_accepted()
    {
        var token = Token();
        var current = (await Read(await Send(HttpMethod.Get, _consent, token))).GetProperty("wording").GetProperty("version").GetString();
        current.ShouldBe(ConsentWordings.MarketingEmail.Version);

        using var noEmail = await Send(HttpMethod.Put, _consent, token, new { optIn = true, wordingVersion = current });
        (await Send(HttpMethod.Put, _profile, token, new { contactEmail = "ada@example.com" })).Dispose();
        using var outdated = await Send(HttpMethod.Put, _consent, token, new { optIn = true, wordingVersion = "marketing-email-2026-11-draft0" });
        using var optIn = await Send(HttpMethod.Put, _consent, token, new { optIn = true, wordingVersion = current });
        using var withdrawal = await Send(HttpMethod.Put, _consent, token, new { optIn = false, wordingVersion = "marketing-email-2026-11-draft0" });
        using var outdatedTraveller = await PutTraveller(token, Guid.NewGuid(), version: "saved-traveller-2026-11-draft0");

        (await Problem(noEmail)).ShouldBe((HttpStatusCode.UnprocessableEntity, "contact-email-required"));
        (await Problem(outdated)).ShouldBe((HttpStatusCode.Conflict, "consent-wording-outdated"));
        (await Read(optIn)).GetProperty("email").GetProperty("optedIn").GetBoolean().ShouldBeTrue();
        var withdrawn = (await Read(withdrawal)).GetProperty("email");
        withdrawn.GetProperty("optedIn").GetBoolean().ShouldBeFalse();
        withdrawn.GetProperty("wordingVersion").GetString().ShouldBe(current);
        (await Problem(outdatedTraveller)).ShouldBe((HttpStatusCode.Conflict, "consent-wording-outdated"));

        var customerId = await CustomerId(token);
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CustomersDbContext>();
        (await db.Set<MarketingConsentRecord>().AsNoTracking().Where(c => c.CustomerId == customerId).OrderBy(c => c.Id)
            .Select(c => new { c.OptedIn, c.WordingVersion }).ToListAsync(Ct))
            .ShouldBe([new { OptedIn = true, WordingVersion = current! }, new { OptedIn = false, WordingVersion = current! }]);
        (await db.Set<SavedTraveller>().AsNoTracking().CountAsync(t => t.CustomerId == customerId, Ct)).ShouldBe(0);
    }

    [Fact]
    public async Task F128_marketing_is_off_by_default_and_a_same_state_request_records_nothing()
    {
        var token = Token();
        (await Send(HttpMethod.Put, _profile, token, new { contactEmail = "ada@example.com" })).Dispose();
        var initial = (await Read(await Send(HttpMethod.Get, _consent, token))).GetProperty("email");

        foreach (var optIn in new[] { false, true, true, false, false })
        {
            (await Send(HttpMethod.Put, _consent, token, new { optIn, wordingVersion = ConsentWordings.MarketingEmail.Version })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        initial.GetProperty("optedIn").GetBoolean().ShouldBeFalse();
        initial.GetProperty("changedAt").ValueKind.ShouldBe(JsonValueKind.Null);
        var customerId = await CustomerId(token);
        using var scope = api.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<CustomersDbContext>().Set<MarketingConsentRecord>().AsNoTracking()
            .Where(c => c.CustomerId == customerId).OrderBy(c => c.Id).Select(c => c.OptedIn).ToListAsync(Ct)).ShouldBe([true, false]);
    }

    [Fact]
    public async Task F129_values_never_appear_in_problems_logs_or_audit_and_responses_carry_no_document_fields()
    {
        var log = new CapturingLog();
        using var host = api.WithWebHostBuilder(b => b
            .UseSetting("Logging:LogLevel:Default", "Trace")
            .ConfigureServices(services => services.AddSingleton<ILoggerProvider>(log)));
        var token = Token();
        var id = Guid.NewGuid();

        using var badEmail = await Send(host, HttpMethod.Put, _profile, token, new { contactEmail = "zq-secret-mail" });
        using var badPhone = await Send(host, HttpMethod.Put, _profile, token, new { contactPhone = "0099887766" });
        using var badName = await Send(host, HttpMethod.Put, $"{_travellers}/{id}", token, Body("Zqxj9", "Wvut8"));
        using var tooLong = await Send(host, HttpMethod.Put, _profile, token, new { displayName = new string('Q', 61) });
        using var profile = await Send(host, HttpMethod.Put, _profile, token, new { displayName = "Zelda Quark", contactEmail = "zelda.quark@example.com", contactPhone = "+21698765432" });
        using var traveller = await Send(host, HttpMethod.Put, $"{_travellers}/{id}", token, Body("Xavier", "Quixote"));
        using var list = await Send(host, HttpMethod.Get, _travellers, token);
        using var deleted = await Send(host, HttpMethod.Delete, $"{_travellers}/{id}", token);

        var problems = string.Concat(await Task.WhenAll(new[] { badEmail, badPhone, badName, tooLong }.Select(r => r.Content.ReadAsStringAsync(Ct))));
        (badEmail.StatusCode, badPhone.StatusCode, badName.StatusCode, tooLong.StatusCode)
            .ShouldBe((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        (await Read(badEmail)).GetProperty("errors").TryGetProperty("contactEmail", out _).ShouldBeTrue();
        (profile.StatusCode, traveller.StatusCode, deleted.StatusCode).ShouldBe((HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.NoContent));
        var listed = await list.Content.ReadAsStringAsync(Ct);
        foreach (var field in new[] { "document", "passport", "number", "nationality", "expiry" })
        {
            listed.ShouldNotContain(field, Case.Insensitive);
        }

        var customerId = await CustomerId(token);
        var audit = (await Audit(customerId, $"customer:{customerId}")).Concat(await Audit(customerId, $"saved-traveller:{id}")).ToList();
        audit.Select(a => a.Action).ShouldBe(["customer.profile.updated", "customer.saved-traveller.saved", "customer.saved-traveller.deleted"]);
        audit[0].After.ShouldBe("fields: displayName, contactEmail, contactPhone");
        var auditText = string.Join('|', audit.Select(a => $"{a.Actor} {a.Target} {a.Before} {a.After}"));
        var logs = string.Join('\n', log.Messages);
        logs.ShouldNotBeEmpty();
        foreach (var value in new[] { "zq-secret-mail", "0099887766", "Zqxj9", "Wvut8", "QQQQQQQQ", "Zelda", "Quark", "zelda.quark", "98765432", "Xavier", "Quixote", "1991-07-04" })
        {
            problems.ShouldNotContain(value);
            logs.ShouldNotContain(value);
            auditText.ShouldNotContain(value);
        }
    }

    [Fact]
    public async Task Deleting_a_saved_traveller_leaves_the_travellers_given_for_an_order_untouched()
    {
        var token = Token();
        var id = Guid.NewGuid();
        (await PutTraveller(token, id)).StatusCode.ShouldBe(HttpStatusCode.Created);
        var orderId = await NewOrder(token);
        using var given = await Send(HttpMethod.Put, $"/api/v1/orders/{orderId}/travellers", token, new
        {
            contact = new { email = "ada@example.com", phone = "+21620123456" },
            travellers = new[] { new { type = "Adult", givenNames = "Ada", surname = "Lovelace", dateOfBirth = "1990-12-10", gender = "Female" } },
        });
        given.StatusCode.ShouldBe(HttpStatusCode.OK);

        (await Send(HttpMethod.Delete, $"{_travellers}/{id}", token)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var again = await Send(HttpMethod.Delete, $"{_travellers}/{id}", token);

        again.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var order = await Read(await Send(HttpMethod.Get, $"/api/v1/orders/{orderId}/travellers", token));
        order.GetProperty("travellers")[0].GetProperty("givenNames").GetString().ShouldBe("Ada");
    }

    // ---------- Helpers ----------

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Token() => TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow);

    private static object Body(string given, string surname, string? version = null) => new
    {
        givenNames = given,
        surname,
        dateOfBirth = "1991-07-04",
        gender = "Female",
        consentWordingVersion = version ?? ConsentWordings.SavedTraveller.Version,
    };

    private Task<HttpResponseMessage> PutTraveller(string token, Guid id, string given = "Ada", string? version = null) =>
        Send(HttpMethod.Put, $"{_travellers}/{id}", token, Body(given, "Lovelace", version));

    private async Task<string> CustomerId(string token) =>
        (await Read(await Send(HttpMethod.Get, _me, token))).GetProperty("customerId").GetString()!;

    private async Task<List<AuditEntry>> Audit(string customerId, string target)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CustomersDbContext>().Set<AuditEntry>().AsNoTracking()
            .Where(a => a.Target == target && a.Actor == $"customer:{customerId}").OrderBy(a => a.Id).ToListAsync(Ct);
    }

    // Searched, selected, revalidated (a changed price accepted) and ordered, as in OrderTravellerEndpointTests.
    private async Task<Guid> NewOrder(string token)
    {
        using var client = api.CreateClient();
        var departure = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(30).ToString("yyyy-MM-dd");
        using var search = await client.PostAsJsonAsync("/api/v1/flights/searches", new { origin = "LHR", destination = "JFK", departureDate = departure }, Ct);
        var found = await Read(search);
        var searchId = found.GetProperty("searchId").GetGuid();
        var offerId = found.GetProperty("offers")[0].GetProperty("offerId").GetGuid();
        var selected = (await Read(await Send(HttpMethod.Post, "/api/v1/flights/selected-offers", token, new { searchId, offerId }))).GetProperty("selectedOfferId").GetGuid();
        using var revalidated = await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selected}/revalidations", token);
        if (revalidated.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            var quote = (await revalidated.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Extensions["priceQuoteId"].ShouldBeOfType<JsonElement>().GetGuid();
            (await Send(HttpMethod.Post, $"/api/v1/flights/selected-offers/{selected}/price-acceptances", token, new { priceQuoteId = quote })).Dispose();
        }

        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders") { Content = JsonContent.Create(new { selectedOfferId = selected }) };
        create.Headers.Add("Idempotency-Key", $"order-{Guid.NewGuid():N}");
        create.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var orderClient = api.CreateClient();
        using var created = await orderClient.SendAsync(create, Ct);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await Read(created)).GetProperty("orderId").GetGuid();
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string url, string? token, object? body = null) => Send(api, method, url, token, body);

    private static async Task<HttpResponseMessage> Send(WebApplicationFactory<Program> host, HttpMethod method, string url, string? token, object? body = null)
    {
        using var client = host.CreateClient();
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

    // Every log message at every level, with its exception, from every category.
    private sealed class CapturingLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
