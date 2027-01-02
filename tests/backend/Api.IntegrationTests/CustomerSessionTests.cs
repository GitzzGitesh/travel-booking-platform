using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Customers;
using TravelBooking.Modules.Customers.Endpoints;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>
/// The customer-web session (ADR 0028), over HTTP with a real SQL Server, signed in with the Development stand-in: an
/// HttpOnly, Secure, SameSite=Lax cookie holding the account only; our customer id mapped on every request; the CSRF
/// header on unsafe requests; never together with a token; sign-out; idle and absolute lifetimes. And the sign-in page's
/// contract (ADR 0052): the options, sign-up, the cancelled and failed returns, local return paths only, and end-session.
/// </summary>
public sealed class CustomerSessionTests(SqlApiFactory api) : IClassFixture<SqlApiFactory>
{
    private const string _session = "/api/v1/session";
    private const string _me = "/api/v1/customers/me";

    [Fact]
    public async Task Signed_out_there_is_no_session_and_sign_in_is_unavailable_without_a_tenant()
    {
        using var host = Host();
        using var client = Client(host);

        (await client.GetAsync(_session, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await client.GetAsync(_me, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var signIn = await client.GetAsync($"{_session}/sign-in?returnUrl=/trips", Ct);
        signIn.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await signIn.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldBe("customer-sign-in-unavailable");
    }

    [Fact]
    public async Task A_session_is_a_lax_http_only_cookie_for_one_customer_who_stays_the_same()
    {
        using var host = Host();
        using var client = Client(host);
        var account = NewAccount();

        using var signedIn = await SignIn(client, account);

        signedIn.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var cookies = signedIn.Headers.GetValues("Set-Cookie").Select(c => c.ToLowerInvariant()).ToList();
        var hint = cookies.Single(c => c.StartsWith("tb-customer-hint=", StringComparison.Ordinal));
        hint.ShouldStartWith("tb-customer-hint=1;"); // a hint for customer-web only: no credential, readable by script
        hint.ShouldNotContain("httponly");
        var cookie = cookies.Single(c => c.StartsWith("__host-tb-customer=", StringComparison.Ordinal));
        cookie.ShouldStartWith("__host-tb-customer=");
        cookie.ShouldContain("path=/");
        cookie.ShouldContain("secure");
        cookie.ShouldContain("samesite=lax");
        cookie.ShouldContain("httponly");
        cookie.ShouldNotContain("expires="); // a browser-session cookie

        var customerId = (await client.GetFromJsonAsync<JsonElement>(_session, Ct)).GetProperty("customerId").GetString();
        customerId.ShouldNotBeNullOrEmpty();
        (await client.GetAsync(_me, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var again = Client(host);
        (await SignIn(again, account)).Dispose();
        (await again.GetFromJsonAsync<JsonElement>(_session, Ct)).GetProperty("customerId").GetString().ShouldBe(customerId); // one account, one customer
        using var other = Client(host);
        (await SignIn(other, NewAccount())).Dispose();
        (await other.GetFromJsonAsync<JsonElement>(_session, Ct)).GetProperty("customerId").GetString().ShouldNotBe(customerId);
    }

    [Fact]
    public async Task Unsafe_requests_need_the_csrf_header_and_so_does_the_development_sign_in()
    {
        using var host = Host();
        using var client = Client(host);
        using var noHeader = await client.PostAsJsonAsync($"{_session}/development-sign-in", new { objectId = NewAccount() }, Ct);
        (await noHeader.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldBe("csrf-header-required");
        (await client.GetAsync(_session, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized); // nobody was signed in

        (await SignIn(client, NewAccount())).Dispose();
        using var withoutHeader = await client.PostAsync($"{_session}/sign-out", null, Ct);
        withoutHeader.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await client.GetAsync(_session, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized); // the refusal ended the session
    }

    [Fact]
    public async Task A_session_and_a_customer_token_together_are_ambiguous_and_refused()
    {
        using var host = Host();
        using var client = Client(host);
        (await SignIn(client, NewAccount())).Dispose();
        using var request = new HttpRequestMessage(HttpMethod.Get, _me);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestCustomerTokens.For($"object-{Guid.NewGuid():N}", DateTimeOffset.UtcNow));

        (await client.SendAsync(request, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden); // authenticated, but no single customer
    }

    [Fact]
    public async Task A_staff_session_is_not_a_customer_and_a_customer_session_is_not_staff()
    {
        using var host = api.WithWebHostBuilder(b => b
            .UseSetting("Authentication:CustomerSession:DevelopmentSignIn", "true")
            .UseSetting("Authentication:StaffSession:DevelopmentSignIn", "true"));
        using var customer = Client(host);
        (await SignIn(customer, NewAccount())).Dispose();
        (await customer.GetAsync("/api/admin/v1/session", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await customer.GetAsync("/api/admin/v1/orders", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        using var staff = Client(host);
        using var staffSignIn = new HttpRequestMessage(HttpMethod.Post, "/api/admin/v1/session/development-sign-in") { Content = JsonContent.Create(new { objectId = TestStaffTokens.Administrator }) };
        staffSignIn.Headers.Add(StaffIdentity.CsrfHeader, "1");
        (await staff.SendAsync(staffSignIn, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await staff.GetAsync(_session, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await staff.GetAsync(_me, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await staff.GetAsync($"/api/v1/orders/{Guid.NewGuid()}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task One_customers_session_never_reaches_another_customers_selection_order_or_travellers()
    {
        using var host = Host();
        using var owner = Client(host);
        (await SignIn(owner, NewAccount())).Dispose();
        var selectedOfferId = await Selected(owner);
        using var revalidated = await Send(owner, HttpMethod.Post, $"/api/v1/flights/selected-offers/{selectedOfferId}/revalidations");
        revalidated.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var order = await Send(owner, HttpMethod.Post, "/api/v1/orders", new { selectedOfferId }, Guid.NewGuid().ToString("N"));
        order.StatusCode.ShouldBe(HttpStatusCode.Created);
        var orderId = (await order.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("orderId").GetGuid();
        (await owner.GetAsync($"/api/v1/orders/{orderId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var other = Client(host);
        (await SignIn(other, NewAccount())).Dispose();
        (await other.GetAsync($"/api/v1/orders/{orderId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.GetAsync($"/api/v1/orders/{orderId}/travellers", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var foreign = await Send(other, HttpMethod.Post, $"/api/v1/flights/selected-offers/{selectedOfferId}/revalidations");
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public void Sign_in_uses_the_customer_tenants_own_authority_as_customer_tokens_do()
    {
        using var host = api.WithWebHostBuilder(b => b
            .UseSetting("Authentication:CustomerSession:Authority", "https://login.test.invalid/common/v2.0")
            .UseSetting("Authentication:CustomerSession:ClientId", "client")
            .UseSetting("Authentication:CustomerSession:ClientSecret", "not-a-real-secret"));

        Should.Throw<InvalidOperationException>(() => host.CreateClient()).Message.ShouldContain("customer tenant's own authority");
    }

    [Fact]
    public async Task An_endpoint_open_to_anonymous_callers_acts_for_the_session_and_never_treats_a_refused_one_as_anonymous()
    {
        using var host = Host();
        using var client = Client(host);
        (await SignIn(client, NewAccount())).Dispose();
        (await Selected(client)).ShouldNotBe(Guid.Empty);

        using var withoutHeader = await client.PostAsJsonAsync("/api/v1/flights/selected-offers", await SearchedOffer(client), Ct);
        withoutHeader.StatusCode.ShouldBe(HttpStatusCode.Unauthorized); // refused, never anonymous
    }

    // F-163: a cookie the server can no longer read, or past its idle time, is never seen by the session's own checks.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_session_that_is_too_old_is_refused_once_and_removed_so_the_next_selection_is_anonymous(bool unreadable)
    {
        using var host = Host();
        using var client = Client(host);
        if (unreadable)
        {
            client.DefaultRequestHeaders.Add("Cookie", "__Host-tb-customer=made-with-keys-we-no-longer-hold");
        }
        else
        {
            (await SignIn(client, NewAccount())).Dispose();
            api.Clock.Advance(TimeSpan.FromMinutes(61));
        }

        using var refused = await Send(client, HttpMethod.Post, "/api/v1/flights/selected-offers", await SearchedOffer(client));

        refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized); // never silently anonymous (ADR 0028)
        SessionCleared(refused);
        client.DefaultRequestHeaders.Remove("Cookie"); // as the browser does now
        (await Selected(client)).ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task A_session_that_is_too_old_is_removed_by_a_signed_in_page_too()
    {
        using var host = Host();
        using var client = Client(host);
        (await SignIn(client, NewAccount())).Dispose();
        api.Clock.Advance(TimeSpan.FromMinutes(61));

        using var refused = await client.GetAsync(_me, Ct);

        refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        SessionCleared(refused);
    }

    private async Task<object> SearchedOffer(HttpClient client)
    {
        var departure = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime).AddDays(30).ToString("yyyy-MM-dd");
        using var searched = await Send(client, HttpMethod.Post, "/api/v1/flights/searches", new { origin = "LHR", destination = "JFK", departureDate = departure });
        var search = await searched.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return new { searchId = search.GetProperty("searchId").GetGuid(), offerId = search.GetProperty("offers")[0].GetProperty("offerId").GetGuid() };
    }

    private async Task<Guid> Selected(HttpClient client)
    {
        using var selected = await Send(client, HttpMethod.Post, "/api/v1/flights/selected-offers", await SearchedOffer(client));
        selected.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await selected.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("selectedOfferId").GetGuid();
    }

    [Fact]
    public async Task A_signed_in_customer_learns_how_to_pay_from_the_provider_and_only_ever_test_tokens_from_the_mock()
    {
        using var host = Host();
        using var client = Client(host);
        (await client.GetAsync("/api/v1/payments/entry", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SignIn(client, NewAccount())).Dispose();

        var entry = await client.GetFromJsonAsync<JsonElement>("/api/v1/payments/entry", Ct);

        entry.GetProperty("mode").GetString().ShouldBe("Test");
        entry.GetProperty("testMethods").EnumerateArray().Select(m => m.GetProperty("token").GetString())
            .ShouldBe(["pm_mock_approved", "pm_mock_declined", "pm_mock_timeout_authorized"]);

        // PAY-04: the currencies it can charge, with their ISO-4217 minor-unit digits (ADR 0010).
        var digits = entry.GetProperty("currencies").EnumerateArray()
            .ToDictionary(c => c.GetProperty("code").GetString()!, c => c.GetProperty("minorUnitDigits").GetInt32());
        (digits["TND"], digits["JPY"], digits["EUR"]).ShouldBe((3, 0, 2));
    }

    [Fact]
    public async Task Sign_out_ends_the_session()
    {
        using var host = Host();
        using var client = Client(host);
        (await SignIn(client, NewAccount())).Dispose();

        using var signedOut = await Send(client, HttpMethod.Post, $"{_session}/sign-out");

        signedOut.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        signedOut.Headers.GetValues("Set-Cookie").ShouldContain(c => c.StartsWith("tb-customer-hint=;", StringComparison.Ordinal)); // the hint goes too
        (await client.GetAsync(_session, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_session_ends_when_idle_and_at_its_absolute_lifetime_however_active()
    {
        using var host = Host();
        using var idle = Client(host);
        (await SignIn(idle, NewAccount())).Dispose();
        api.Clock.Advance(TimeSpan.FromMinutes(61));
        (await idle.GetAsync(_session, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        using var active = Client(host);
        (await SignIn(active, NewAccount())).Dispose();
        for (var elapsed = TimeSpan.Zero; elapsed < TimeSpan.FromHours(11.5); elapsed += TimeSpan.FromMinutes(30))
        {
            api.Clock.Advance(TimeSpan.FromMinutes(30)); // each request renews the idle timeout (sliding)
            (await active.GetAsync(_session, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        api.Clock.Advance(TimeSpan.FromMinutes(31));
        (await active.GetAsync(_session, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // The tenant sign-in's gate (after the ID token is validated): the same refusals as for customer tokens, and a
    // session that holds the account only.
    [Fact]
    public async Task Tenant_sign_in_needs_a_customer_account_and_no_reserved_claims_and_keeps_only_the_account()
    {
        var account = NewAccount();
        var signedIn = await SignInWithIdToken(new Claim("iss", "https://login.test.invalid/customers/v2.0"), new Claim("oid", account), new Claim("name", "A Person"));
        signedIn.Result.ShouldBeNull();
        signedIn.Principal!.Identities.ShouldHaveSingleItem().AuthenticationType.ShouldBe(CustomerIdentity.SessionScheme);
        signedIn.Principal.Claims.Select(c => (c.Type, c.Value)).ShouldBe([("iss", "https://login.test.invalid/customers/v2.0"), ("oid", account)]);
        signedIn.Properties!.Items.ShouldContainKey("tb_signed_in_at");
        signedIn.Properties.RedirectUri.ShouldBe("/trips");

        (await SignInWithIdToken(new Claim("iss", "https://login.test.invalid/customers/v2.0"))).Result!.Failure.ShouldNotBeNull();
        (await SignInWithIdToken(new Claim("iss", "https://login.test.invalid/customers/v2.0"), new Claim("oid", account), new Claim("idtyp", "app")))
            .Result!.Failure.ShouldNotBeNull();
        (await SignInWithIdToken(new Claim("iss", "https://login.test.invalid/customers/v2.0"), new Claim("oid", account),
            new Claim(CustomerIdentity.CustomerIdClaim, "someone-else"))).Result!.Failure.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_development_customer_session_made_with_the_hosts_keys_is_accepted_in_development()
    {
        // The counterpart of EndpointAuthorizationTests.A_development_session_never_authenticates_outside_development: the
        // same forged session is valid here, so its refusal there is the Development-only rule, not a broken cookie.
        const HttpStatusCode expected = HttpStatusCode.OK;
        using var host = api.WithWebHostBuilder(b => b.UseEnvironment("Development"));
        var options = host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>()
            .Get(CustomerIdentity.SessionScheme);
        var ticket = new AuthenticationTicket(CustomerSessions.SessionPrincipal(CustomerSessions.DevelopmentIssuer, NewAccount()),
            CustomerSessions.Start(host.Services.GetRequiredService<TimeProvider>()), CustomerIdentity.SessionScheme);
        using var client = Client(host);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/session");
        request.Headers.Add("Cookie", $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}");

        (await client.SendAsync(request, Ct)).StatusCode.ShouldBe(expected);
    }

    [Theory]
    [InlineData("/", true)]
    [InlineData("/trips?tab=upcoming", true)]
    [InlineData("//evil.example", false)]
    [InlineData("/\\evil.example", false)]
    [InlineData("https://evil.example/", false)]
    [InlineData("/a\r\nb", false)]
    [InlineData(null, false)]
    public void Sign_in_returns_to_local_paths_only(string? returnUrl, bool local) =>
        CustomerSessionEndpoints.IsLocal(returnUrl).ShouldBe(local);

    // ---- The sign-in page and federated sign-out (ADR 0052, F-130 to F-134) ----

    private const string _tenantAuthority = "https://login.test.invalid/customers/v2.0";
    private const string _authorizeEndpoint = "https://login.test.invalid/customers/oauth2/v2.0/authorize";
    private const string _endSessionEndpoint = "https://login.test.invalid/customers/oauth2/v2.0/logout";

    // F-132: without a tenant the page is told sign-in is unavailable, and a direct hit keeps its 503 (first test above).
    [Fact]
    public async Task Without_a_tenant_the_sign_in_options_say_unavailable_and_an_unknown_mode_is_400()
    {
        using var host = Host();
        using var client = Client(host);

        var options = await client.GetFromJsonAsync<JsonElement>($"{_session}/sign-in-options", Ct);
        options.GetProperty("available").GetBoolean().ShouldBeFalse();

        foreach (var mode in new[] { "admin", "SIGN-UP", "signup" })
        {
            using var unknown = await client.GetAsync($"{_session}/sign-in?mode={mode}&returnUrl=/trips", Ct);
            unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest, mode);
            (await unknown.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldBe("invalid-request");
        }

        (await client.GetAsync($"{_session}/sign-in?mode=sign-up", Ct)).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task With_a_tenant_sign_in_is_available_and_sign_up_asks_the_tenant_to_create_an_account()
    {
        using var host = TenantHost(endSession: true);
        using var client = Client(host);

        var options = await client.GetFromJsonAsync<JsonElement>($"{_session}/sign-in-options", Ct);
        options.GetProperty("available").GetBoolean().ShouldBeTrue();

        var (signUp, signUpQuery) = await Challenge(client, host, "returnUrl=%2Ftrips&mode=sign-up");
        signUp.RedirectUri.ShouldBe("/trips");
        signUpQuery["prompt"].ToString().ShouldBe("create");
        signUpQuery["scope"].ToString().ShouldBe("openid"); // ADR 0028: no more than the identity

        var (signIn, signInQuery) = await Challenge(client, host, "returnUrl=%2Ftrips&mode=sign-in");
        signIn.RedirectUri.ShouldBe("/trips");
        signInQuery.ContainsKey("prompt").ShouldBeFalse();
        (await Challenge(client, host, "returnUrl=%2Ftrips")).Query.ContainsKey("prompt").ShouldBeFalse(); // sign-in is the default
    }

    // F-133: a foreign return path never reaches a redirect, however it is spelled or encoded.
    [Theory]
    [InlineData("%2F%2Fevil.example", "/")]
    [InlineData("%2F%5Cevil.example", "/")]
    [InlineData("https%3A%2F%2Fevil.example%2F", "/")]
    [InlineData("%2Fa%0D%0Ab", "/")]
    [InlineData("%2F%252F%2Fevil.example", "/%2F/evil.example")] // decoded once: a path on this site
    [InlineData("%2Ftrips%3Ftab%3Dpast", "/trips?tab=past")]
    public async Task A_foreign_return_url_on_sign_in_comes_back_to_the_home_page(string encodedReturnUrl, string expected)
    {
        using var host = TenantHost(endSession: true);
        using var client = Client(host);

        var (properties, _) = await Challenge(client, host, $"returnUrl={encodedReturnUrl}");

        properties.RedirectUri.ShouldBe(expected);
    }

    // F-131 and F-133: a cancel at the tenant (access_denied) is not a security event; any other failure is. Both return to
    // the sign-in page with a local path only, and no session is made.
    [Theory]
    [InlineData("/trips?tab=past", "%2Ftrips%3Ftab%3Dpast")]
    [InlineData("//evil.example", "%2F")]
    [InlineData("/\\evil.example", "%2F")]
    [InlineData(null, "%2F")]
    public async Task A_cancelled_or_failed_sign_in_returns_to_the_sign_in_page_with_a_local_path_and_only_a_failure_is_logged(
        string? returnUrl, string expectedReturnUrl)
    {
        var refusals = new RefusalLog();
        using var host = api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(refusals)));
        using var scope = host.Services.CreateScope();
        var scheme = new AuthenticationScheme(CustomerSessions.SignInScheme, null, typeof(OpenIdConnectHandler));
        var properties = returnUrl is null ? null : new AuthenticationProperties { RedirectUri = returnUrl };

        var cancelled = new AccessDeniedContext(new DefaultHttpContext { RequestServices = scope.ServiceProvider }, scheme, new OpenIdConnectOptions())
        {
            Properties = properties,
        };
        await CustomerSessions.CancelledAsync(cancelled);

        cancelled.Result!.Handled.ShouldBeTrue(); // no ticket, no session
        cancelled.Response.Headers.Location.ToString().ShouldBe($"/sign-in?error=cancelled&returnUrl={expectedReturnUrl}");
        cancelled.Response.Headers.SetCookie.ShouldBeEmpty();
        refusals.Messages.ShouldBeEmpty(); // the customer changed their mind: nothing was refused

        var failed = new RemoteFailureContext(new DefaultHttpContext { RequestServices = scope.ServiceProvider }, scheme, new OpenIdConnectOptions(),
            new InvalidOperationException("The tenant answered with an error."))
        {
            Properties = properties,
        };
        await CustomerSessions.FailedAsync(failed);

        failed.Result!.Handled.ShouldBeTrue();
        failed.Response.Headers.Location.ToString().ShouldBe($"/sign-in?error=failed&returnUrl={expectedReturnUrl}");
        failed.Response.Headers.SetCookie.ShouldBeEmpty();
        refusals.Messages.ShouldHaveSingleItem().ShouldContain("(sign-in-failed)");
    }

    // ADR 0052: end-session ends the local session first, then goes to the tenant when it is configured.
    [Fact]
    public async Task End_session_without_a_tenant_clears_the_session_and_returns_to_the_signed_out_page()
    {
        using var host = Host();
        using var client = Client(host);
        (await SignIn(client, NewAccount())).Dispose();

        using var ended = await client.GetAsync($"{_session}/end-session", Ct);

        ended.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        ended.Headers.Location!.OriginalString.ShouldBe("/?signed-out=1");
        SessionCleared(ended);
        (await client.GetAsync(_session, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        using var anonymous = await Client(host).GetAsync($"{_session}/end-session", Ct); // nobody signed in: the same answer
        anonymous.Headers.Location!.OriginalString.ShouldBe("/?signed-out=1");
    }

    [Fact]
    public async Task End_session_with_a_tenant_clears_the_session_and_continues_at_the_tenant_without_a_token()
    {
        using var host = TenantHost(endSession: true);
        using var client = Client(host);

        using var ended = await client.GetAsync($"{_session}/end-session", Ct);

        ended.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = ended.Headers.Location!;
        location.GetLeftPart(UriPartial.Path).ShouldBe(_endSessionEndpoint);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query);
        query["post_logout_redirect_uri"].ToString().ShouldBe("https://localhost/api/v1/session/signed-out");
        query.ContainsKey("id_token_hint").ShouldBeFalse(); // no tokens are kept (ADR 0028)
        TenantOptions(host).StateDataFormat.Unprotect(query["state"])!.RedirectUri.ShouldBe("/?signed-out=1");
        SessionCleared(ended);
    }

    // F-134: the tenant's step cannot start (no end_session_endpoint, or its metadata unreachable): the local session is
    // already gone, and the customer lands on the signed-out page.
    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task End_session_when_the_tenant_step_fails_still_ends_the_local_session(bool? endSession)
    {
        using var host = TenantHost(endSession);
        using var client = Client(host);

        using var ended = await client.GetAsync($"{_session}/end-session", Ct);

        ended.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        ended.Headers.Location!.OriginalString.ShouldBe("/?signed-out=1");
        SessionCleared(ended);
    }

    private static void SessionCleared(HttpResponseMessage response)
    {
        var cookies = response.Headers.GetValues("Set-Cookie").Select(c => c.ToLowerInvariant()).ToList();
        cookies.ShouldContain(c => c.StartsWith("__host-tb-customer=;", StringComparison.Ordinal) && c.Contains("expires=thu, 01 jan 1970"));
        cookies.ShouldContain(c => c.StartsWith("tb-customer-hint=;", StringComparison.Ordinal));
    }

    // A configured tenant whose metadata is given here (nothing is fetched): with or without an end_session_endpoint, or
    // (null) with metadata that cannot be read at all.
    private WebApplicationFactory<Program> TenantHost(bool? endSession) =>
        api.WithWebHostBuilder(b => b
            .UseSetting("Authentication:Customers:Authority", _tenantAuthority)
            .UseSetting("Authentication:Customers:RequiredScope", "orders.readwrite")
            .UseSetting("Authentication:CustomerSession:Authority", _tenantAuthority)
            .UseSetting("Authentication:CustomerSession:ClientId", "client")
            .UseSetting("Authentication:CustomerSession:ClientSecret", "not-a-real-secret")
            .ConfigureTestServices(services => services.Configure<OpenIdConnectOptions>(CustomerSessions.SignInScheme, options =>
            {
                if (endSession is null)
                {
                    options.ConfigurationManager = new UnreachableMetadata();
                    return;
                }

                options.Configuration = new Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration
                {
                    Issuer = _tenantAuthority,
                    AuthorizationEndpoint = _authorizeEndpoint,
                    EndSessionEndpoint = endSession.Value ? _endSessionEndpoint : null,
                };
            })));

    private static OpenIdConnectOptions TenantOptions(WebApplicationFactory<Program> host) =>
        host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<OpenIdConnectOptions>>().Get(CustomerSessions.SignInScheme);

    // The challenge: a redirect to the tenant's authorize endpoint (never anywhere else), and the properties in its state.
    private static async Task<(AuthenticationProperties Properties, Dictionary<string, Microsoft.Extensions.Primitives.StringValues> Query)> Challenge(
        HttpClient client, WebApplicationFactory<Program> host, string query)
    {
        using var challenge = await client.GetAsync($"{_session}/sign-in?{query}", Ct);
        challenge.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = challenge.Headers.Location!;
        location.GetLeftPart(UriPartial.Path).ShouldBe(_authorizeEndpoint);
        var parameters = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query);
        parameters["redirect_uri"].ToString().ShouldBe("https://localhost/api/v1/session/callback");
        return (TenantOptions(host).StateDataFormat.Unprotect(parameters["state"])!, parameters);
    }

    private sealed class UnreachableMetadata : Microsoft.IdentityModel.Protocols.IConfigurationManager<Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration>
    {
        public Task<Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) =>
            throw new InvalidOperationException("IDX20803: Unable to obtain configuration (test).");

        public void RequestRefresh()
        {
        }
    }

    // The security log's refusals (CustomerSessionRefused, reason codes only).
    private sealed class RefusalLog : Microsoft.Extensions.Logging.ILoggerProvider, Microsoft.Extensions.Logging.ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => logLevel >= Microsoft.Extensions.Logging.LogLevel.Warning;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (eventId.Name is "CustomerSessionRefused")
            {
                Messages.Enqueue(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<TokenValidatedContext> SignInWithIdToken(params Claim[] idTokenClaims)
    {
        using var scope = api.Services.CreateScope();
        var context = new TokenValidatedContext(
            new DefaultHttpContext { RequestServices = scope.ServiceProvider },
            new AuthenticationScheme(CustomerSessions.SignInScheme, null, typeof(OpenIdConnectHandler)),
            new OpenIdConnectOptions(),
            new ClaimsPrincipal(new ClaimsIdentity(idTokenClaims, "id_token")),
            new AuthenticationProperties { RedirectUri = "/trips" });
        await CustomerSessions.SignedInAsync(context);
        return context;
    }

    private WebApplicationFactory<Program> Host() =>
        api.WithWebHostBuilder(b => b.UseSetting("Authentication:CustomerSession:DevelopmentSignIn", "true"));

    // HTTPS, as the Secure cookie requires; cookies kept like a browser; no redirects followed.
    private static HttpClient Client(WebApplicationFactory<Program> host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = true });

    private static Task<HttpResponseMessage> SignIn(HttpClient client, string objectId) =>
        Send(client, HttpMethod.Post, $"{_session}/development-sign-in", new { objectId });

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, object? body = null, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add(CustomerIdentity.CsrfHeader, "1");
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request, Ct);
    }

    private static string NewAccount() => Guid.NewGuid().ToString("D");
}
