using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.BuildingBlocks.Health;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Access.Contracts;
using TravelBooking.Modules.Customers.Application;
using TravelBooking.Modules.Customers.Contracts;
using TravelBooking.Modules.Customers.Endpoints;
using TravelBooking.Modules.Customers.Infrastructure;
using TravelBooking.Modules.Orders.Contracts;

namespace TravelBooking.Modules.Customers;

/// <summary>
/// The Customers module (architecture overview: customer profiles, saved travellers, consents). Today it owns customer
/// authentication (ADR 0008): it validates customer bearer tokens (Entra External ID) and maps the account (the token's
/// issuer and user object id, <c>oid</c>) to our internal customer id, added in its own identity
/// (<see cref="CustomerIdentity"/>). It keeps the travellers each order needs (Q9, ADR 0020) and the customer's own
/// account: profile, marketing consent and saved travellers (ADR 0051).
/// </summary>
public static class CustomersModule
{
    /// <summary>
    /// <c>Authentication:Customers</c>. Tenant values come from configuration (Key Vault / user-secrets), never from
    /// code: <c>Authority</c> is the External ID tenant's OpenID Connect authority (its metadata supplies the issuer and
    /// signing keys), <c>Audience</c> the Api's application id, and <c>RequiredScope</c> the delegated scope customer
    /// tokens must carry (required once an authority is set). Until they are set, every customer token is refused.
    /// </summary>
    public const string SettingsSection = "Authentication:Customers";

    public static IServiceCollection AddCustomersModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<CustomerDirectory>();
        services.AddScoped<ICustomerStore, SqlCustomerStore>();
        services.AddDatabaseReadiness<CustomersDbContext>();
        services.AddDbContext<CustomersDbContext>(options => options.UseSqlServer(
            configuration.GetConnectionString(CustomersDbContext.ConnectionStringName)
                ?? throw new InvalidOperationException($"Connection string '{CustomersDbContext.ConnectionStringName}' is not configured."),
            sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", CustomersDbContext.Schema)));

        // Personal data (Q9, ADR 0020): travellers, contacts and encrypted documents, with their retention.
        services.AddScoped<IPersonalDataStore, SqlPersonalDataStore>();
        services.AddScoped<ILegalHoldReleaseStore, SqlLegalHoldReleaseStore>();
        services.AddScoped<LegalHoldReleaseHandler>();
        services.AddScoped<SaveOrderTravellersHandler>();
        services.AddScoped<OrderTravellersQuery>();
        services.AddScoped<SaveTravelDocumentHandler>();
        services.AddScoped<IOrderTravellers, OrderTravellersReadinessQuery>();
        services.AddScoped<IOrderContacts, OrderContactsQuery>();
        services.AddScoped<IOrderTravellerNames, OrderTravellerNamesQuery>(); // ADR 0053
        services.AddScoped<IOrderInvoiceDetails, OrderInvoiceQuery>(); // ADR 0057
        services.AddScoped<ITravellerOrderLookup, SqlTravellerOrderLookup>(); // BO-1: staff search by surname (ids only)
        services.AddScoped<TravelDocumentReader>();
        services.AddScoped<LegalHoldHandler>();
        services.AddScoped<PersonalDataPurger>();
        services.AddSingleton<IDocumentProtector, AesGcmDocumentProtector>();
        services.AddOptions<DocumentEncryptionOptions>().Bind(configuration.GetSection(DocumentEncryptionOptions.SectionName))
            .Validate(AesGcmDocumentProtector.IsWellFormed, "Customers:DocumentEncryption keys must be base64 of 32 bytes, and ActiveKeyId must name one of them.")
            .ValidateOnStart();
        services.AddOptions<PersonalDataRetentionOptions>()
            .Bind(configuration.GetSection(PersonalDataRetentionOptions.SectionName))
            .Validate(o => o.PersonalDataMonthsAfterTravel > 0 && o.DocumentDaysAfterTravel > 0 && o.LegalHoldReleaseGraceDays >= 0, "Customers:Retention periods must be positive (the legal-hold release grace may be 0).")
            .ValidateOnStart();
        // The customer's own account (ADR 0051): profile, marketing consent, saved travellers.
        services.AddScoped<ICustomerAccountStore, SqlCustomerAccountStore>();
        services.AddScoped<CustomerProfileQuery>();
        services.AddScoped<SaveProfileHandler>();
        services.AddScoped<EraseProfileHandler>();
        services.AddScoped<MarketingConsentQuery>();
        services.AddScoped<SetMarketingConsentHandler>();
        services.AddScoped<SavedTravellersQuery>();
        services.AddScoped<SaveSavedTravellerHandler>();
        services.AddScoped<DeleteSavedTravellerHandler>();
        // Wishlist, price alerts, devices, read notices, deletion request (ADR 0062). The wallet is example data, in Development only.
        services.AddScoped<IAccountListsStore, SqlAccountListsStore>();
        services.AddScoped<AccountListsHandler>();
        services.AddScoped<AccountDeletionHandler>();
        services.AddSingleton<ICustomerWallet>(provider => provider.GetRequiredService<IHostEnvironment>().IsDevelopment()
            ? new SampleCustomerWallet(provider.GetRequiredService<TimeProvider>())
            : new NoCustomerWallet());
        services.AddValidation(); // the request types in this module's Endpoints namespace (ADR 0003)
        return services;
    }

    /// <summary>
    /// Customer authentication and the customer policy (ADR 0008, ADR 0028), for the host that serves the customer
    /// endpoints: the Api only. It is web-host composition (authentication schemes, and authorization policies that need
    /// endpoint routing), so a host without HTTP endpoints (the Worker) never composes it: it has no request to
    /// authenticate, and ASP.NET's authorization services cannot be built without routing.
    /// </summary>
    public static IServiceCollection AddCustomersAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(SettingsSection);
        var authority = settings["Authority"] is { Length: > 0 } configuredAuthority ? configuredAuthority : null;
        var requiredScope = settings["RequiredScope"] is { Length: > 0 } scope ? scope : null;
        if (authority is not null && requiredScope is null)
        {
            // Without a scope, any token issued for the Api's audience (an app-only token, for instance) would count as a customer.
            throw new InvalidOperationException($"{SettingsSection}:RequiredScope is required when {SettingsSection}:Authority is set.");
        }

        // Only the customer endpoints authenticate customers (their policy names the scheme). The host suppresses the
        // automatic default scheme, so no token is validated (nor a customer looked up) on anonymous routes such as
        // search or the payment webhook.
        services.AddAuthentication()
            .AddJwtBearer(CustomerIdentity.Scheme, options =>
            {
                options.Authority = authority;
                options.Audience = settings["Audience"] is { Length: > 0 } audience ? audience : null;
                options.RequireHttpsMetadata = true;
                options.IncludeErrorDetails = false; // a refused token is not explained to the caller
                options.MapInboundClaims = false; // keep the token's claim names as issued
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    RequireSignedTokens = true,
                    RequireExpirationTime = true,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    ClockSkew = TimeSpan.FromMinutes(2),
                    AuthenticationType = CustomerIdentity.Scheme,
                };
                options.Events = new JwtBearerEvents { OnTokenValidated = MapToCustomerAsync };
            })
            .AddCustomerSession(services, configuration); // customer-web (ADR 0028)

        services.AddAuthorization(options => options.AddPolicy(CustomerIdentity.Policy, policy =>
        {
            // A customer token or the customer-web session (ADR 0028), never both at once (CustomerIdentity refuses an
            // ambiguous customer identity). The scope check applies to tokens: the session has no scope.
            policy.AddAuthenticationSchemes(CustomerIdentity.Scheme, CustomerIdentity.SessionScheme)
                .RequireAuthenticatedUser()
                .RequireAssertion(context => context.User.CustomerId() is not null);
            if (requiredScope is not null)
            {
                policy.RequireAssertion(context =>
                    !context.User.Identities.Any(i => i.IsAuthenticated && i.AuthenticationType == CustomerIdentity.Scheme)
                    || context.User.FindFirstValue("scp")?.Split(' ').Contains(requiredScope, StringComparer.Ordinal) == true);
            }
        }));
        return services;
    }

    /// <summary>The Worker's Customers job: applying the personal-data retention (Q9). Never registered in the Api.</summary>
    public static IServiceCollection AddCustomersBackgroundJobs(this IServiceCollection services)
    {
        services.AddBackgroundJob<PurgePersonalDataJob, CustomersDbContext>(PurgePersonalDataJob.Name, TimeSpan.FromHours(1));
        services.AddIntegrationEventHandler<OrderAbandoned, OrderAbandonedHandler>();
        services.AddProcessedMessagePurge<CustomersDbContext>("customers.purge-processed-messages");
        return services;
    }

    /// <summary>
    /// The staff endpoints for personal data (ADR 0022), under the admin route group: the legal hold (Q9), for staff with
    /// MFA and the personal-data.legal-hold permission only, recorded and audited in the same save.
    /// </summary>
    public static IEndpointRouteBuilder MapCustomersAdminEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/orders").WithTags("Personal data (staff)")
            .MapPut("/{orderId:guid}/legal-hold", AdminLegalHoldEndpoints.Set)
            .WithName("SetLegalHold")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PersonalDataLegalHold))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // ADR 0026: releasing a hold is maker-checker (requested by one person, decided by another).
        var orders = endpoints.MapGroup("/orders").WithTags("Personal data (staff)");
        orders.MapGet("/{orderId:guid}/legal-hold", AdminLegalHoldReleaseEndpoints.Status)
            .WithName("GetLegalHold")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.OrdersRead))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        orders.MapPost("/{orderId:guid}/legal-hold/release-requests", AdminLegalHoldReleaseEndpoints.Request)
            .WithName("RequestLegalHoldRelease")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PersonalDataLegalHold))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        var releases = endpoints.MapGroup("/legal-hold/release-requests").WithTags("Personal data (staff)");
        releases.MapGet("/", AdminLegalHoldReleaseEndpoints.Pending)
            .WithName("ListLegalHoldReleaseRequests")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PersonalDataLegalHoldApprove))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        releases.MapPost("/{requestId:guid}/decision", AdminLegalHoldReleaseEndpoints.Decide)
            .WithName("DecideLegalHoldRelease")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PersonalDataLegalHoldApprove))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        releases.MapPost("/{requestId:guid}/withdrawal", AdminLegalHoldReleaseEndpoints.Withdraw)
            .WithName("WithdrawLegalHoldRelease")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PersonalDataLegalHold))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return endpoints;
    }

    /// <summary>The signed-in customer's own endpoints.</summary>
    public static IEndpointRouteBuilder MapCustomersEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // An order's travellers and booker contact (Q9): the owner's order only, while it awaits payment.
        var travellers = endpoints.MapGroup("/orders/{orderId:guid}/travellers").WithTags("Travellers")
            .RequireAuthorization(CustomerIdentity.Policy)
            .RequireCustomerWriteLimit(); // per customer (Q10); per address too, from the /api/v1 group
        travellers.MapPut("/", OrderTravellersEndpoints.Save)
            .WithName("SaveOrderTravellers")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        travellers.MapGet("/", OrderTravellersEndpoints.Get)
            .WithName("GetOrderTravellers")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        travellers.MapPut("/{position:int}/document", OrderTravellersEndpoints.SaveDocument)
            .WithName("SaveTravelDocument")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        MapSessionEndpoints(endpoints);

        endpoints.MapGroup("/customers").WithTags("Customers")
            .MapGet("/me", CurrentCustomerEndpoint.Handle)
            .WithName("GetCurrentCustomer")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .RequireAuthorization(CustomerIdentity.Policy);

        MapAccountEndpoints(endpoints);
        return endpoints;
    }

    // The customer's own account (ADR 0051), always "me": no customer id in the route. Writes are limited per customer
    // (Q10) and, with the session, need the CSRF header (ADR 0028).
    private static void MapAccountEndpoints(IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/customers/me").WithTags("Account")
            .RequireAuthorization(CustomerIdentity.Policy)
            .RequireCustomerWriteLimit();

        me.MapGet("/profile", CustomerAccountEndpoints.GetProfile)
            .WithName("GetCustomerProfile")
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapPut("/profile", CustomerAccountEndpoints.SaveProfile)
            .WithName("SaveCustomerProfile")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        me.MapDelete("/profile", CustomerAccountEndpoints.EraseProfile)
            .WithName("EraseCustomerProfile")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        me.MapGet("/marketing-consent", CustomerAccountEndpoints.GetMarketingConsent)
            .WithName("GetMarketingConsent")
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapPut("/marketing-consent", CustomerAccountEndpoints.SetMarketingConsent)
            .WithName("SetMarketingConsent")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        me.MapGet("/travellers", CustomerAccountEndpoints.ListTravellers)
            .WithName("ListSavedTravellers")
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapPut("/travellers/{travellerId:guid}", CustomerAccountEndpoints.SaveTraveller)
            .WithName("SaveSavedTraveller")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        me.MapDelete("/travellers/{travellerId:guid}", CustomerAccountEndpoints.DeleteTraveller)
            .WithName("DeleteSavedTraveller")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        AccountListsEndpoints.Map(me);
    }

    // The customer-web session (ADR 0028, ADR 0052). Sign-in, its options and end-session are anonymous by nature;
    // everything else needs a signed-in customer.
    private static void MapSessionEndpoints(IEndpointRouteBuilder endpoints)
    {
        var session = endpoints.MapGroup("/session").WithTags("Customer session");

        session.MapGet("/", CustomerSessionEndpoints.Current)
            .WithName("GetCustomerSession")
            .RequireAuthorization(CustomerIdentity.Policy)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        session.MapGet("/sign-in", CustomerSessionEndpoints.SignIn)
            .WithName("SignInCustomer")
            .AllowAnonymous()
            .Produces(StatusCodes.Status302Found)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // The sign-in page's options (ADR 0052): anonymous like sign-in, and rate limited with the /api/v1 group.
        session.MapGet("/sign-in-options", CustomerSessionEndpoints.SignInOptions)
            .WithName("GetCustomerSignInOptions")
            .AllowAnonymous();

        // Federated sign-out (ADR 0052): a top-level navigation, so anonymous; it ends the local session first.
        session.MapGet("/end-session", CustomerSessionEndpoints.EndSession)
            .WithName("EndCustomerSession")
            .AllowAnonymous()
            .Produces(StatusCodes.Status302Found);

        session.MapPost("/sign-out", (Delegate)CustomerSessionEndpoints.SignOut)
            .WithName("SignOutCustomer")
            .RequireAuthorization(CustomerIdentity.Policy)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        var services = endpoints.ServiceProvider;
        if (services.GetRequiredService<IHostEnvironment>().IsDevelopment()
            && services.GetRequiredService<IOptions<CustomerSessionOptions>>().Value.DevelopmentSignIn)
        {
            session.MapPost("/development-sign-in", CustomerSessionEndpoints.DevelopmentSignIn)
                .WithName("SignInCustomerForDevelopment")
                .AllowAnonymous()
                .ProducesValidationProblem()
                .ProducesProblem(StatusCodes.Status400BadRequest);
        }
    }

    // Only we issue the internal customer id: a token or session that carries the claim in any spelling is refused.
    internal static bool HasReservedClaims(ClaimsPrincipal principal) =>
        principal.Claims.Any(c => string.Equals(c.Type, CustomerIdentity.CustomerIdClaim, StringComparison.OrdinalIgnoreCase))
        || principal.Identities.Any(i => string.Equals(i.AuthenticationType, CustomerIdentity.MappedIdentityType, StringComparison.OrdinalIgnoreCase));

    // After the token's signature, issuer, audience and lifetime are validated: map the account to our customer. The
    // issuer and the user object id are read from the validated token itself, never by a (case-insensitive) claim lookup.
    private static async Task MapToCustomerAsync(TokenValidatedContext context)
    {
        var principal = context.Principal!;

        if (HasReservedClaims(principal))
        {
            context.Fail("The token carries a reserved claim.");
            return;
        }

        // A customer is a user: app-only tokens (Entra's idtyp "app") are refused.
        if (context.SecurityToken is not JsonWebToken token
            || (token.TryGetPayloadValue<string>("idtyp", out var tokenType) && string.Equals(tokenType, "app", StringComparison.OrdinalIgnoreCase))
            || !token.TryGetPayloadValue<string>("oid", out var objectId))
        {
            context.Fail("The token does not identify a customer account.");
            return;
        }

        var directory = context.HttpContext.RequestServices.GetRequiredService<CustomerDirectory>();
        if (await directory.ResolveAsync(token.Issuer, objectId, context.HttpContext.RequestAborted) is not { } customerId)
        {
            context.Fail("The token does not identify a customer account.");
            return;
        }

        principal.AddIdentity(new ClaimsIdentity([new Claim(CustomerIdentity.CustomerIdClaim, customerId)], CustomerIdentity.MappedIdentityType));
    }
}
