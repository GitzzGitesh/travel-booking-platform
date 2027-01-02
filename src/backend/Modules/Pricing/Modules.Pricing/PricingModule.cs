using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.BuildingBlocks.Health;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Access.Contracts;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Pricing.Application;
using TravelBooking.Modules.Pricing.Contracts;
using TravelBooking.Modules.Pricing.Endpoints;
using TravelBooking.Modules.Pricing.Infrastructure;

namespace TravelBooking.Modules.Pricing;

/// <summary>
/// The Pricing module's entry point (ADR 0038): markup and service-fee rules changed with maker-checker, and
/// <see cref="ICustomerPricing"/> for Flights and Hotels. Both hosts register it (search and selection in the Api; Flights and
/// Hotels are composed in the Worker too); only the Api maps its staff endpoints.
/// </summary>
public static class PricingModule
{
    public static IServiceCollection AddPricingModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);

        // The module's own schema. The connection string is needed only when the database is first used, never to build the
        // context (as for Hotels): Flights and Hotels construct ICustomerPricing for every search, so without it pricing fails
        // on use inside CustomerPricing, which fails closed (PricingUnavailableException: 503 try-again), never a 500 while
        // resolving services. Migrations are never applied at startup (database rules).
        services.AddDatabaseReadiness<PricingDbContext>();
        services.AddDbContext<PricingDbContext>(options =>
        {
            void Sql(Microsoft.EntityFrameworkCore.Infrastructure.SqlServerDbContextOptionsBuilder sql)
            {
                sql.MigrationsHistoryTable("__EFMigrationsHistory", PricingDbContext.Schema);
                sql.EnableRetryOnFailure();
            }

            if (configuration.GetConnectionString(PricingDbContext.ConnectionStringName) is { Length: > 0 } connectionString)
            {
                options.UseSqlServer(connectionString, Sql);
            }
            else
            {
                options.UseSqlServer(Sql);
            }
        });
        services.AddScoped<IPricingStore, SqlPricingStore>();
        services.AddScoped<ICustomerPricing, CustomerPricing>();
        services.AddScoped<PricingChangeHandler>();
        services.AddScoped<IPromoCodeStore, SqlPromoCodeStore>(); // ADR 0054
        services.AddScoped<IPromoCodes, PromoCodeReservations>();
        services.AddScoped<PromoCodeHandler>();
        services.AddValidation(); // the request types in this module's Endpoints namespace (ADR 0003)
        return services;
    }

    /// <summary>What Orders' events do to held promo code uses (ADR 0054): the Worker only, where the outboxes are dispatched.</summary>
    public static IServiceCollection AddPricingBackgroundJobs(this IServiceCollection services)
    {
        services.AddIntegrationEventHandler<OrderBookingSettled, PromoRedemptionSettlement>();
        services.AddIntegrationEventHandler<OrderAbandoned, PromoRedemptionSettlement>();
        services.AddIntegrationEventHandler<OrderPromoCodeRemoved, PromoRedemptionSettlement>();
        return services;
    }

    /// <summary>Pricing rules and their changes (ADR 0038, maker-checker), under the admin route group; every change is audited.</summary>
    public static IEndpointRouteBuilder MapPricingAdminEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/pricing").WithTags("Pricing (staff)");

        group.MapGet("/rules", AdminPricingEndpoints.ListRules)
            .WithName("ListPricingRules")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PricingRead))
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/changes", AdminPricingEndpoints.ListChanges)
            .WithName("ListPricingChanges")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PricingRead))
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/changes", AdminPricingEndpoints.Propose)
            .WithName("ProposePricingChange")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PricingPropose))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/changes/{changeId:guid}/decisions", AdminPricingEndpoints.Decide)
            .WithName("DecidePricingChange")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PricingApprove))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/changes/{changeId:guid}/withdrawal", AdminPricingEndpoints.Withdraw)
            .WithName("WithdrawPricingChange")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PricingPropose))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // ADR 0054: promo codes, with the same permissions and maker-checker as the rules.
        group.MapGet("/promo-codes", AdminPromoCodeEndpoints.List)
            .WithName("ListPromoCodes")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PricingRead))
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        group.MapGet("/promo-codes/{promoCodeId:guid}", AdminPromoCodeEndpoints.Get)
            .WithName("GetPromoCode")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.PricingRead))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        PromoCodeWrite(group.MapPost("/promo-codes", AdminPromoCodeEndpoints.Propose).WithName("ProposePromoCode"), StaffPermissions.PricingPropose);
        PromoCodeWrite(group.MapPost("/promo-codes/{promoCodeId:guid}/decisions", AdminPromoCodeEndpoints.Decide).WithName("DecidePromoCode"), StaffPermissions.PricingApprove)
            .ProducesProblem(StatusCodes.Status404NotFound);
        PromoCodeWrite(group.MapPost("/promo-codes/{promoCodeId:guid}/withdrawal", AdminPromoCodeEndpoints.Withdraw).WithName("WithdrawPromoCode"), StaffPermissions.PricingPropose)
            .ProducesProblem(StatusCodes.Status404NotFound);
        PromoCodeWrite(group.MapPost("/promo-codes/{promoCodeId:guid}/retirement", AdminPromoCodeEndpoints.Retire).WithName("RetirePromoCode"), StaffPermissions.PricingPropose)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return endpoints;

        static RouteHandlerBuilder PromoCodeWrite(RouteHandlerBuilder endpoint, string permission) => endpoint
            .RequireAuthorization(StaffIdentity.PolicyFor(permission))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }
}
