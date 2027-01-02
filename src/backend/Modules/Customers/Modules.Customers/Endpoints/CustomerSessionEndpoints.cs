using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Customers.Application;

namespace TravelBooking.Modules.Customers.Endpoints;

/// <summary>Development only: sign in as this customer account (a lowercase GUID object id), without a tenant.</summary>
public sealed class DevelopmentCustomerSignInRequest
{
    [Required]
    [StringLength(36, MinimumLength = 36)]
    [RegularExpression("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    public string? ObjectId { get; init; }
}

/// <summary>
/// The customer-web session (ADR 0028). Thin: sign-in is the OpenID Connect handler's, and the signed-in customer comes
/// from the validated session or token only.
/// </summary>
internal static class CustomerSessionEndpoints
{
    public const int MaxReturnUrlLength = 2048;

    // For the UI only (what to show); the server checks every call itself.
    public static Ok<CustomerSessionResponse> Current(ClaimsPrincipal user) => TypedResults.Ok(new CustomerSessionResponse(user.CustomerId()!));

    public const string SignInMode = "sign-in";

    /// <summary>Sign-up: the same user flow with <c>prompt=create</c>, so the tenant opens on "create account" (ADR 0052).</summary>
    public const string SignUpMode = "sign-up";

    // mode: sign-in (the default) or sign-up; anything else is 400, with or without a tenant.
    public static async Task<Results<ChallengeHttpResult, ProblemHttpResult>> SignIn(
        IAuthenticationSchemeProvider schemes, string? returnUrl = null, string? mode = null)
    {
        if (mode is not (null or SignInMode or SignUpMode))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, type: "invalid-request",
                title: $"mode is {SignInMode} or {SignUpMode}.");
        }

        if (!await SignInConfigured(schemes))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, type: "customer-sign-in-unavailable",
                title: "Sign-in is not available yet. Try again later.");
        }

        var properties = new OpenIdConnectChallengeProperties { RedirectUri = IsLocal(returnUrl) ? returnUrl : "/" };
        if (mode == SignUpMode)
        {
            properties.Prompt = "create"; // sent on the authorization request only, never kept in the state
        }

        return TypedResults.Challenge(properties, [CustomerSessions.SignInScheme]);
    }

    // What the sign-in page may offer (ADR 0052): whether the tenant is configured (sign-in can start, and sign-out
    // continues at the tenant). It says nothing about any customer.
    public static async Task<Ok<CustomerSignInOptionsResponse>> SignInOptions(IAuthenticationSchemeProvider schemes)
    {
        return TypedResults.Ok(new CustomerSignInOptionsResponse(await SignInConfigured(schemes)));
    }

    // Federated sign-out (ADR 0052): the local session ends first, whatever happens next; then the tenant's
    // end_session_endpoint when the tenant is configured (it returns through SignedOutCallbackPath), otherwise straight
    // to the signed-out page. A tenant step that cannot start never leaves the customer signed in here.
    public static async Task<Results<EmptyHttpResult, RedirectHttpResult>> EndSession(HttpContext http, IAuthenticationSchemeProvider schemes)
    {
        await http.AuthenticateAsync(CustomerIdentity.SessionScheme); // anonymous route: read the session, so its device is forgotten too (ADR 0062)
        await http.SignOutAsync(CustomerIdentity.SessionScheme);
        if (await SignInConfigured(schemes))
        {
            try
            {
                await http.SignOutAsync(CustomerSessions.SignInScheme, new AuthenticationProperties { RedirectUri = CustomerSessions.SignedOutPage });
                return TypedResults.Empty; // the handler answered with the redirect to the tenant
            }
            catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException or IOException)
            {
                CustomerSessions.EndSessionUnavailable(http, exception);
            }
        }

        return TypedResults.Redirect(CustomerSessions.SignedOutPage);
    }

    private static async Task<bool> SignInConfigured(IAuthenticationSchemeProvider schemes) =>
        await schemes.GetSchemeAsync(CustomerSessions.SignInScheme) is not null;

    public static async Task<NoContent> SignOut(HttpContext http)
    {
        await http.SignOutAsync(CustomerIdentity.SessionScheme);
        return TypedResults.NoContent();
    }

    // Development only (mapped there, and startup refuses the setting elsewhere): a stand-in for the tenant's sign-in.
    // The CSRF header is required here too, so another site cannot sign a browser in (login CSRF).
    public static async Task<Results<NoContent, ProblemHttpResult>> DevelopmentSignIn(
        DevelopmentCustomerSignInRequest request, HttpContext http, CustomerDirectory directory, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        if (!CustomerSessions.HasCsrfHeader(http.Request))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, type: "csrf-header-required",
                title: $"The {CustomerIdentity.CsrfHeader} header is required.");
        }

        if (await directory.ResolveAsync(CustomerSessions.DevelopmentIssuer, request.ObjectId, cancellationToken) is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, type: "invalid-request", title: "objectId is a lowercase GUID.");
        }

        await http.SignInAsync(CustomerIdentity.SessionScheme,
            CustomerSessions.SessionPrincipal(CustomerSessions.DevelopmentIssuer, request.ObjectId!), CustomerSessions.Start(timeProvider));
        return TypedResults.NoContent();
    }

    // A path on this site only: never another origin ("//host", "/\host") and no control characters (as for staff, ADR 0023).
    internal static bool IsLocal(string? url) =>
        url is { Length: > 0 and <= MaxReturnUrlLength } && url[0] == '/'
        && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'))
        && url.All(c => c is > ' ' and <= '~' && c != '\\');
}

/// <param name="CustomerId">Our internal customer id; every call is still checked on the server.</param>
internal sealed record CustomerSessionResponse(string CustomerId);

/// <param name="Available">Whether sign-in can start: the customer tenant is configured (otherwise sign-in answers 503).</param>
internal sealed record CustomerSignInOptionsResponse(bool Available);
