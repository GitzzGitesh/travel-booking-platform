using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.Modules.Access.Infrastructure;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// BO-1, the staff directory over HTTP with a real SQL Server: names and emails from sign-in (PII: shown to staff with
/// access.staff.read, never logged or audited), and the Amadeus sign an Administrator sets (access.staff.manage; unique, audited). F-92.
/// </summary>
public sealed class StaffDirectoryEndpointTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _staff = "/api/admin/v1/access/staff";

    // F-92: without the access permissions, the directory is neither listed nor changed (403, a StaffAuthorizationDenied event).
    [Fact]
    public async Task Only_staff_with_access_permissions_may_list_the_directory_or_set_a_sign()
    {
        var log = new CapturedLog();
        using var host = api.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ILoggerProvider>(log)));
        var target = await StaffIdOf(host, NewAccount(), "Target One", "target.one@staff.test");

        foreach (var account in new[] { TestStaffTokens.Operations, TestStaffTokens.Unassigned })
        {
            using var list = await Send(host, HttpMethod.Get, _staff, TestStaffTokens.For(account));
            using var set = await Send(host, HttpMethod.Put, $"{_staff}/{target}/amadeus-sign", TestStaffTokens.For(account), new { sign = "ZZ01", reason = "TICKET-1" });
            (list.StatusCode, set.StatusCode).ShouldBe((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
        }

        using var anonymous = await Send(host, HttpMethod.Get, _staff, null);
        using var allowed = await Send(host, HttpMethod.Get, $"{_staff}?limit=100", TestStaffTokens.For(TestStaffTokens.Administrator));
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK);
        log.Events.Count(e => e == "StaffAuthorizationDenied").ShouldBeGreaterThanOrEqualTo(4);
        (await Entry(target)).GetProperty("amadeusSign").ValueKind.ShouldBe(JsonValueKind.Null); // nothing was changed
    }

    // F-92: the directory has permissions of its own. Seeing names and emails (PII) is not implied by seeing role grants,
    // and setting a sign (a direct write, no checker) is not implied by being allowed to request a role change (maker).
    [Fact]
    public async Task The_directory_has_its_own_permissions_held_by_administrators_only()
    {
        var policies = api.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IEndpointNameMetadata>()?.EndpointName is "ListStaffDirectory" or "SetStaffAmadeusSign")
            .ToDictionary(
                e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IEndpointNameMetadata>()!.EndpointName,
                e => string.Join(',', e.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>().Select(a => a.Policy)));
        policies.ShouldBe(new Dictionary<string, string>
        {
            ["ListStaffDirectory"] = "staff:access.staff.read",
            ["SetStaffAmadeusSign"] = "staff:access.staff.manage",
        }, ignoreOrder: true);

        foreach (var account in new[] { TestStaffTokens.Operations, TestStaffTokens.Privacy, TestStaffTokens.Legal, TestStaffTokens.Finance, TestStaffTokens.Commercial })
        {
            (await PermissionsOf(account)).ShouldNotContain(p => p.StartsWith("access.staff.", StringComparison.Ordinal), account);
        }

        (await PermissionsOf(TestStaffTokens.Administrator)).ShouldContain("access.staff.read");
        (await PermissionsOf(TestStaffTokens.Administrator)).ShouldContain("access.staff.manage");
    }

    private async Task<List<string>> PermissionsOf(string account)
    {
        using var session = await Send(api, HttpMethod.Get, "/api/admin/v1/session", TestStaffTokens.For(account));
        session.StatusCode.ShouldBe(HttpStatusCode.OK);
        return [.. (await Read(session)).GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!)];
    }

    [Fact]
    public async Task Setting_a_sign_already_held_by_another_staff_member_is_a_conflict()
    {
        var first = await StaffIdOf(api, NewAccount(), null, null);
        var second = await StaffIdOf(api, NewAccount(), null, null);
        var sign = NewSign();

        using var taken = await SetSign(first, sign);
        using var again = await SetSign(second, sign.ToLowerInvariant());

        taken.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Problem(again)).ShouldBe((HttpStatusCode.Conflict, "amadeus-sign-taken"));
        (await Entry(second)).GetProperty("amadeusSign").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task An_invalid_sign_or_missing_reason_is_a_client_error()
    {
        var target = await StaffIdOf(api, NewAccount(), null, null);

        using var tooShort = await SetSign(target, "A");
        using var notLettersOrDigits = await SetSign(target, "AB-1");
        using var noReason = await Send(api, HttpMethod.Put, $"{_staff}/{target}/amadeus-sign", Admin(), new { sign = "AB12" });
        using var unknown = await Send(api, HttpMethod.Put, $"{_staff}/{Guid.NewGuid():N}/amadeus-sign", Admin(), new { sign = NewSign(), reason = "TICKET-1" });

        tooShort.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Problem(notLettersOrDigits)).ShouldBe((HttpStatusCode.BadRequest, "invalid-request"));
        noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Problem(unknown)).ShouldBe((HttpStatusCode.NotFound, "staff-member-not-found"));
    }

    [Fact]
    public async Task Setting_the_same_sign_again_changes_nothing_and_audits_nothing()
    {
        var target = await StaffIdOf(api, NewAccount(), null, null);
        var sign = NewSign();

        using var first = await SetSign(target, sign);
        using var repeat = await SetSign(target, sign);

        (first.StatusCode, repeat.StatusCode).ShouldBe((HttpStatusCode.OK, HttpStatusCode.OK));
        (await Read(repeat)).GetProperty("amadeusSign").GetString().ShouldBe(sign);
        (await AuditFor(target)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_sign_change_is_audited_with_the_sign_and_never_the_name_or_email()
    {
        var target = await StaffIdOf(api, NewAccount(), "Grace Hopper", "grace.hopper@staff.test");
        var sign = NewSign();

        using var set = await SetSign(target, sign, "TICKET-42");
        using var cleared = await Send(api, HttpMethod.Put, $"{_staff}/{target}/amadeus-sign", Admin(), new { reason = "TICKET-43" });

        (set.StatusCode, cleared.StatusCode).ShouldBe((HttpStatusCode.OK, HttpStatusCode.OK));
        var audit = await AuditFor(target);
        audit.Select(a => (a.Action, a.Before, a.After)).ShouldBe(
        [
            ("access.staff.amadeus-sign.set", "sign:none", $"sign:{sign}; TICKET-42"),
            ("access.staff.amadeus-sign.set", $"sign:{sign}", "sign:none; TICKET-43"),
        ]);
        audit.ShouldAllBe(a => a.Actor.StartsWith("staff:") && !a.Actor.Contains("Grace"));
        string.Join('|', audit.Select(a => $"{a.Actor} {a.Target} {a.Before} {a.After}")).ShouldNotContain("grace", Case.Insensitive);
    }

    [Fact]
    public async Task Staff_names_and_emails_never_appear_in_logs_or_audit_entries()
    {
        var log = new CapturedLog();
        using var host = api.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ILoggerProvider>(log)));
        var name = "Katherine Johnson";
        var email = "katherine.johnson@staff.test";
        var target = await StaffIdOf(host, NewAccount(), name, email);

        using var list = await Send(host, HttpMethod.Get, $"{_staff}?limit=100", Admin());
        using var set = await Send(host, HttpMethod.Put, $"{_staff}/{target}/amadeus-sign", Admin(), new { sign = NewSign(), reason = "TICKET-7" });
        using var refused = await Send(host, HttpMethod.Get, _staff, TestStaffTokens.For(TestStaffTokens.Unassigned));

        (await list.Content.ReadAsStringAsync(Ct)).ShouldContain(email); // shown to staff with access.staff.read
        set.StatusCode.ShouldBe(HttpStatusCode.OK);
        log.Messages.ShouldNotBeEmpty();
        log.Messages.ShouldNotContain(m => m.Contains("Katherine", StringComparison.OrdinalIgnoreCase) || m.Contains(email, StringComparison.OrdinalIgnoreCase));
        using var scope = api.Services.CreateScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AccessDbContext>().Set<AuditEntry>().AsNoTracking().ToListAsync(Ct);
        entries.ShouldNotContain(a => (a.Before + a.After + a.Actor + a.Target).Contains("katherine", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_sign_in_records_the_name_and_email_and_a_missing_claim_keeps_the_stored_value()
    {
        var account = NewAccount();
        var target = await StaffIdOf(api, account, "Dorothy Vaughan", "Dorothy.Vaughan@Staff.Test");
        var first = await Entry(target);
        (first.GetProperty("displayName").GetString(), first.GetProperty("email").GetString()).ShouldBe(("Dorothy Vaughan", "dorothy.vaughan@staff.test"));

        api.Clock.Advance(TimeSpan.FromMinutes(5));
        await StaffIdOf(api, account, null, null); // no name or email claim: kept
        var kept = await Entry(target);
        (kept.GetProperty("displayName").GetString(), kept.GetProperty("profileUpdatedAt").GetDateTimeOffset())
            .ShouldBe(("Dorothy Vaughan", first.GetProperty("profileUpdatedAt").GetDateTimeOffset()));

        await StaffIdOf(api, account, "Dorothy J. Vaughan", null, preferredUsername: "dvaughan@staff.test"); // the address fallback
        var renamed = await Entry(target);
        (renamed.GetProperty("displayName").GetString(), renamed.GetProperty("email").GetString()).ShouldBe(("Dorothy J. Vaughan", "dvaughan@staff.test"));
    }

    // ---------- Helpers ----------

    private static string Admin() => TestStaffTokens.For(TestStaffTokens.Administrator);

    private static string NewAccount() => Guid.NewGuid().ToString("D");

    // A sign no other test uses: 8 letters or digits.
    private static string NewSign() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    // Signs the account in with a staff token carrying these claims (its first request creates the staff member), and
    // returns our staff id.
    private static async Task<string> StaffIdOf(WebApplicationFactory<Program> host, string objectId, string? name, string? email, string? preferredUsername = null)
    {
        List<Claim> claims = [];
        if (name is not null)
        {
            claims.Add(new Claim("name", name));
        }

        if (email is not null)
        {
            claims.Add(new Claim("email", email));
        }

        if (preferredUsername is not null)
        {
            claims.Add(new Claim("preferred_username", preferredUsername));
        }

        using var session = await Send(host, HttpMethod.Get, "/api/admin/v1/session", TestStaffTokens.For(objectId, extraClaims: claims));
        session.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await Read(session)).GetProperty("staffId").GetString()!["staff:".Length..];
    }

    private Task<HttpResponseMessage> SetSign(string staffId, string sign, string reason = "TICKET-1") =>
        Send(api, HttpMethod.Put, $"{_staff}/{staffId}/amadeus-sign", Admin(), new { sign, reason });

    // The directory entry, read through the list (all pages).
    private async Task<JsonElement> Entry(string staffId)
    {
        string? cursor = null;
        do
        {
            using var page = await Send(api, HttpMethod.Get, cursor is null ? $"{_staff}?limit=100" : $"{_staff}?limit=100&cursor={cursor}", Admin());
            var body = await Read(page);
            foreach (var entry in body.GetProperty("staff").EnumerateArray().Where(e => e.GetProperty("staffId").GetString() == staffId))
            {
                return entry;
            }

            cursor = body.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        throw new InvalidOperationException("Not in the directory.");
    }

    private async Task<List<AuditEntry>> AuditFor(string staffId)
    {
        using var scope = api.Services.CreateScope();
        var target = $"staff:{staffId}";
        return await scope.ServiceProvider.GetRequiredService<AccessDbContext>().Set<AuditEntry>().AsNoTracking()
            .Where(a => a.Target == target).OrderBy(a => a.Id).ToListAsync(Ct);
    }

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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Every log message the host writes (all categories and levels), and the event names.
    private sealed class CapturedLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ConcurrentQueue<string> Events { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Enqueue(formatter(state, exception) + " " + exception);
            if (eventId.Name is { } name)
            {
                Events.Enqueue(name);
            }
        }

        public void Dispose()
        {
        }
    }
}
