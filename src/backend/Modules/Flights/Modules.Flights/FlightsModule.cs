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
using TravelBooking.Modules.Flights.Application;
using TravelBooking.Modules.Flights.Endpoints;
using TravelBooking.Modules.Flights.Infrastructure;

namespace TravelBooking.Modules.Flights;

/// <summary>
/// The Flights module's entry point. The host registers the module, maps its endpoints, and composes an
/// <see cref="Ports.IFlightProvider"/> adapter (ADR 0004, ADR 0014).
/// </summary>
public static class FlightsModule
{
    public static IServiceCollection AddFlightsModule(this IServiceCollection services, IConfiguration configuration)
    {
        // The .NET 10 validation source generator only sees endpoints in the compilation that calls
        // AddValidation, so each module calls it for its own request types (ADR 0003).
        services.AddValidation();
        services.TryAddSingleton(TimeProvider.System);
        // Providers by id: an offer is always revalidated and booked by the provider that made it.
        services.AddOptions<FlightProviderComposition>().Bind(configuration.GetSection("Flights")).ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<FlightProviderComposition>, FlightProviderCompositionValidator>();
        services.AddScoped(provider => new FlightProviders(
            provider.GetServices<Ports.IFlightProvider>(),
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<FlightProviderComposition>>().Value.SearchProviderId));

        // Airport and airline reference data (names, IANA time zones): core data, not part of the provider port (ADR 0014).
        services.TryAddSingleton<IAirportDirectory, Infrastructure.ReferenceData.EmbeddedAirportDirectory>();
        services.TryAddSingleton<IAirlineDirectory, Infrastructure.ReferenceData.EmbeddedAirlineDirectory>();
        services.AddSingleton<BookingWindow>();
        services.AddScoped<SearchFlightsHandler>();
        services.AddScoped<SearchDateFaresHandler>();
        services.AddScoped<SelectFlightOfferHandler>();
        services.AddScoped<RevalidateSelectedOfferHandler>();
        services.AddScoped<AcceptSelectedOfferPriceHandler>();
        services.AddScoped<FlightAddOnsHandler>();

        // Supplier booking calls for the Phase 3 order orchestration; no endpoint maps them yet (ADR 0005).
        services.AddScoped<FlightSupplierBooking>();
        services.AddScoped<FlightSupplierFulfilment>();

        // The module's public surface for other modules (Contracts): Orders read confirmed selections through it.
        services.AddScoped<Contracts.IFlightSelections, FlightSelections>();
        services.AddScoped<Contracts.IFlightItineraries, FlightItineraries>();
        services.AddScoped<Contracts.IFlightBookings, FlightBookings>();

        // Search results are held in HybridCache (ADR 0011: in-memory L1; Redis L2 later is configuration only).
        services.AddHybridCache(options => options.MaximumPayloadBytes = FlightSearchCache.MaximumPayloadBytes);
        services.AddSingleton<FlightSearchCache>();
        services.AddSingleton<DateFaresCache>();

        // The module's own schema. The connection string is resolved when the context is first used, so search works
        // in environments without a database. Migrations are never applied at startup (database rules).
        services.AddDatabaseReadiness<FlightsDbContext>();
        services.AddDbContext<FlightsDbContext>(options => options.UseSqlServer(
            configuration.GetConnectionString(FlightsDbContext.ConnectionStringName)
                ?? throw new InvalidOperationException($"Connection string '{FlightsDbContext.ConnectionStringName}' is not configured."),
            sql =>
            {
                sql.MigrationsHistoryTable("__EFMigrationsHistory", FlightsDbContext.Schema);
                sql.EnableRetryOnFailure();
            }));
        services.AddScoped<ISelectedOfferStore, SqlSelectedOfferStore>();
        return services;
    }

    /// <summary>The Worker's Flights job: deleting expired selections no order uses (ADR 0060). Never registered in the Api.</summary>
    public static IServiceCollection AddFlightsBackgroundJobs(this IServiceCollection services) =>
        services.AddBackgroundJob<PurgeExpiredSelectionsJob, FlightsDbContext>(PurgeExpiredSelectionsJob.Name, RowRetention.Interval);

    public static IEndpointRouteBuilder MapFlightsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/flights").WithTags("Flights");

        // Public search: anonymous by design (security rules). It calls the supplier, so it has the tighter per-client
        // limit; the host's /api/v1 group limits every other endpoint here.
        group.MapPost("/searches", SearchFlightsEndpoint.Handle)
            .WithName("SearchFlights")
            .RequireRateLimiting(RateLimitPolicies.SupplierCalls)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous();

        // The fare strip above the results (ADR 0056): at most one supplier call, often none (DateFaresCache). Its own limit,
        // so the strip every results page asks for does not use up the customer's searches.
        group.MapPost("/date-fares", SearchDateFaresEndpoint.Handle)
            .WithName("SearchFlightDateFares")
            .RequireRateLimiting(RateLimitPolicies.DateFares)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous();

        // Airport lookup for the From and To fields (CUS-03): public reference data, anonymous by design, with no supplier
        // call and no personal data. The host's /api/v1 group limits it per client; the query is never logged.
        group.MapGet("/airports", AirportLookupEndpoint.Handle)
            .WithName("SearchAirports")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous();

        // Anonymous, or a signed-in customer (a bearer token must then be valid, else 401), who then owns the selection:
        // only the owner may revalidate it, accept its price or order it. Rate limited per client.
        group.MapPost("/selected-offers", SelectFlightOfferEndpoint.Handle)
            .WithName("SelectFlightOffer")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous();

        // Revalidation before any booking step (F-01..F-03). An anonymous selection is open to anyone holding its
        // unguessable id; an owned one to its owner only (anyone else: 404, as for an unknown selection).
        group.MapPost("/selected-offers/{selectedOfferId:guid}/revalidations", SelectedOfferRevalidationEndpoints.Revalidate)
            .WithName("RevalidateSelectedFlightOffer")
            .RequireRateLimiting(RateLimitPolicies.SupplierCalls)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Produces<SelectedOfferProblemResponse>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous();

        group.MapPost("/selected-offers/{selectedOfferId:guid}/price-acceptances", SelectedOfferRevalidationEndpoints.AcceptPrice)
            .WithName("AcceptSelectedFlightOfferPrice")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Produces<SelectedOfferProblemResponse>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous();

        // Seats, meals, bags and insurance for a selection, and the price of the customer's choices (ADR 0061): reads, with
        // the same ownership rule as the price check. Mostly answered from a cache, so the group's own limit applies.
        group.MapGet("/selected-offers/{selectedOfferId:guid}/add-ons", FlightAddOnsEndpoints.List)
            .WithName("ListFlightAddOns")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous();

        group.MapPost("/selected-offers/{selectedOfferId:guid}/add-on-quotes", FlightAddOnsEndpoints.Quote)
            .WithName("QuoteFlightAddOns")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .AllowAnonymous();

        return endpoints;
    }
}
