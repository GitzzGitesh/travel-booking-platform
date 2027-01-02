using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.BuildingBlocks.Health;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Access.Contracts;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Endpoints;
using TravelBooking.Modules.Orders.Infrastructure;
using TravelBooking.Modules.Orders.Infrastructure.Documents;

namespace TravelBooking.Modules.Orders;

/// <summary>
/// The Orders module's entry point (ADR 0005). Its endpoints are the signed-in customer's own orders (ADR 0008; Q8:
/// sign-in required), including checkout: authorize → book → capture (ADR 0005, ADR 0021).
/// </summary>
public static class OrdersModule
{
    public static IServiceCollection AddOrdersModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<OrderItemSelections>();
        services.AddScoped<CreateOrderHandler>();
        services.AddScoped<AuthorizeCheckoutHandler>();
        services.AddScoped<PromoCodeHandler>(); // ADR 0054
        services.AddScoped<BookingOrchestrator>();
        services.AddScoped<FlightTicketing>(); // ADR 0036
        services.AddScoped<FlightCancellations>(); // ADR 0037
        services.AddOptions<TicketingOptions>()
            .Bind(configuration.GetSection(TicketingOptions.SectionName))
            .Validate(o => o.LookupAfter > TimeSpan.Zero && o.NotIssuedConclusiveAfter >= o.LookupAfter && o.UnresolvedAfter > o.NotIssuedConclusiveAfter
                    && o.WarningBefore > TimeSpan.Zero,
                "Orders:Ticketing needs 0 < LookupAfter <= NotIssuedConclusiveAfter < UnresolvedAfter, and WarningBefore > 0.")
            .ValidateOnStart();
        services.AddScoped<ResolveBookingReviewHandler>();
        services.AddOptions<BookingReconciliationOptions>()
            .Bind(configuration.GetSection(BookingReconciliationOptions.SectionName))
            .Validate(o => o.LookupAfter > TimeSpan.Zero && o.NotFoundConclusiveAfter >= o.LookupAfter && o.ManualReviewAfter > o.NotFoundConclusiveAfter,
                "Orders:BookingReconciliation needs 0 < LookupAfter <= NotFoundConclusiveAfter < ManualReviewAfter.")
            .ValidateOnStart();
        services.AddScoped<IOrderTravellerNeeds, OrderTravellerNeedsQuery>();
        services.AddScoped<IOrderedSelections, SqlOrderedSelections>(); // ADR 0060: which expired selections must stay
        services.AddScoped<CustomerOrderDetailsQuery>(); // the customer's own order page, with what each item booked
        services.AddScoped<OperationsOrderDetailsQuery>(); // the operations order page, with its hotel stays

        // The module's own schema. The connection string is resolved on first use; migrations are never applied at
        // startup (database rules).
        services.AddDatabaseReadiness<OrdersDbContext>();
        services.AddDbContext<OrdersDbContext>(options => options.UseSqlServer(
            configuration.GetConnectionString(OrdersDbContext.ConnectionStringName)
                ?? throw new InvalidOperationException($"Connection string '{OrdersDbContext.ConnectionStringName}' is not configured."),
            sql =>
            {
                sql.MigrationsHistoryTable("__EFMigrationsHistory", OrdersDbContext.Schema);
                sql.EnableRetryOnFailure();
            }));
        services.AddScoped<IOrderStore, SqlOrderStore>();
        services.AddScoped<IOrderSearchStore, SqlOrderSearchStore>(); // BO-1: the staff search and queue counts
        services.AddScoped<OperationsOrderSearch>();
        services.AddOptions<OrderSearchOptions>(); // fixed bounds of a search by surname (tests change them)
        services.AddScoped<OperationsQueueCountsQuery>();
        // The staff names come from Access (IStaffDirectory), which only the Api composes; the Worker has no staff reads, so
        // there the order page's query (never used) gets no names. Access registers the real one after this, and it wins.
        services.TryAddScoped<Access.Contracts.IStaffDirectory, NoStaffNames>();
        services.AddKeyedScoped<IOutboxDeadLetters, OutboxDeadLetters<OrdersDbContext>>(OutboxKey); // ADR 0040: staff list and replay of given-up messages
        services.AddScoped<IRefundCaseStore, SqlRefundCaseStore>();
        services.AddScoped<ICancellationRequestStore, SqlCancellationRequestStore>();
        services.AddScoped<IOrderHistory, SqlOrderHistory>();
        services.AddScoped<CancellationRequestHandler>();
        services.AddScoped<RefundCaseHandler>();
        services.AddScoped<RefundQuoteQuery>(); // ADR 0037
        services.AddScoped<CustomerCancellationQuoteQuery>(); // CUS-18: the customer's estimate, through the same quote
        // ADR 0053: the travel documents. Their issuer is required outside Development (no customer gets one without it).
        services.AddOptions<TripDocumentsOptions>()
            .Bind(configuration.GetSection(TripDocumentsOptions.SectionName))
            .Validate<IHostEnvironment>((o, environment) => environment.IsDevelopment() || o.Issuer.IsComplete,
                "Orders:TripDocuments:Issuer needs LegalName, Address and Email outside Development.")
            .ValidateOnStart();
        services.TryAddSingleton<ITripDocumentRenderer, MigraDocTripDocumentRenderer>();
        services.AddScoped<TripDocumentQuery>();
        services.AddScoped<ITripDocuments>(provider => provider.GetRequiredService<TripDocumentQuery>());
        services.AddScoped<ITripDocumentResendStore, SqlTripDocumentResendStore>();
        services.AddScoped<TripDocumentResendHandler>();
        services.AddOptions<RefundOptions>()
            .Bind(configuration.GetSection(RefundOptions.SectionName))
            .Validate(o => o.IsValid(), "Refunds: fees must not be negative, and ExecutionTargetDays must be positive.")
            .ValidateOnStart();
        services.AddValidation(); // the request types in this module's Endpoints namespace (ADR 0003)
        return services;
    }

    /// <summary>The customer's order endpoints: every one requires a signed-in customer and acts on their own orders only.</summary>
    public static IEndpointRouteBuilder MapOrdersEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/orders").WithTags("Orders").RequireAuthorization(CustomerIdentity.Policy)
            .RequireCustomerWriteLimit(); // per customer (Q10); per address too, from the /api/v1 group

        group.MapPost("/", OrderEndpoints.Create)
            .WithName("CreateFlightOrder")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/{orderId:guid}/checkout", OrderEndpoints.Checkout)
            .WithName("CheckoutOrder")
            .ProducesValidationProblem()
            .Produces<CheckoutResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ADR 0054: one promo code per order, until payment starts.
        group.MapPut("/{orderId:guid}/promo-code", OrderEndpoints.ApplyPromoCode)
            .WithName("ApplyPromoCode")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapGet("/{orderId:guid}/promo-offers", OrderEndpoints.ListPromoOffers)
            .WithName("ListPromoOffers")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapDelete("/{orderId:guid}/promo-code", OrderEndpoints.RemovePromoCode)
            .WithName("RemovePromoCode")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/{orderId:guid}", OrderEndpoints.Get)
            .WithName("GetOrder")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        // ADR 0029: "My trips", and asking to cancel (operations act on it; nothing is cancelled here).
        group.MapGet("/", CancellationRequestEndpoints.ListMine)
            .WithName("ListMyOrders")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        // CUS-18: an indicative estimate before asking to cancel; a flight's is a (paid) supplier read.
        group.MapGet("/{orderId:guid}/cancellation-quote", OrderEndpoints.Quote)
            .WithName("GetCancellationQuote")
            .RequireRateLimiting(RateLimitPolicies.SupplierCalls)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapPost("/{orderId:guid}/cancellation-requests", CancellationRequestEndpoints.Request)
            .WithName("RequestCancellation")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        group.MapPost("/{orderId:guid}/cancellation-requests/{requestId:guid}/withdrawal", CancellationRequestEndpoints.Withdraw)
            .WithName("WithdrawCancellationRequest")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // CUS-16 (ADR 0053): the PDF of the confirmed bookings, rendered on demand, and emailing it again.
        group.MapGet("/{orderId:guid}/trip-document", TripDocumentEndpoints.Download)
            .WithName("DownloadTripDocument")
            .RequireCustomerDocumentLimit() // rendering costs CPU: its own per-customer budget
            .Produces<Stream>(StatusCodes.Status200OK, TripDocument.ContentType) // a binary string in the contract
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        group.MapPost("/{orderId:guid}/trip-document-resends", TripDocumentEndpoints.Resend)
            .WithName("ResendTripDocument")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return endpoints;
    }

    /// <summary>
    /// The staff endpoints for orders (ADR 0022), under the admin route group: each requires a staff member with MFA and
    /// the named permission, never a customer token. Every change is audited in the same save.
    /// </summary>
    public static IEndpointRouteBuilder MapOrdersAdminEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/orders").WithTags("Orders (staff)");

        group.MapGet("/", AdminOrderEndpoints.Queue)
            .WithName("ListOrdersForOperations")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.OrdersRead))
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/search", AdminOrderEndpoints.Search)
            .WithName("SearchOrdersForOperations")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.OrdersRead))
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // BO-1: the dashboard's queue sizes (each extra count only with the permission of its list).
        group.MapGet("/queue-counts", AdminOrderEndpoints.QueueCounts)
            .WithName("GetOperationsQueueCounts")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.OrdersRead))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/{orderId:guid}", AdminOrderEndpoints.Get)
            .WithName("GetOrderForOperations")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.OrdersRead))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/{orderId:guid}/items/{itemId:guid}/review-checks", AdminOrderEndpoints.CheckReview)
            .WithName("CheckBookingReview")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.BookingsReviewResolve))
            .RequireRateLimiting(RateLimitPolicies.SupplierCalls) // every check is a (paid) supplier lookup
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // ADR 0025: a person's outcome (no supplier call): cancelled at the supplier's desk, or accepted as booked.
        group.MapPost("/{orderId:guid}/items/{itemId:guid}/review-outcomes", AdminOrderEndpoints.RecordOutcome)
            .WithName("RecordBookingReviewOutcome")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.BookingsReviewResolve))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // ADR 0040: a flight found booked after it was concluded not booked is cancelled through the supplier (no refund case).
        group.MapPost("/{orderId:guid}/items/{itemId:guid}/supplier-cancellations", AdminOrderEndpoints.CancelLateBooking)
            .WithName("CancelLateBookingAtSupplier")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.BookingsReviewResolve))
            .RequireRateLimiting(RateLimitPolicies.SupplierCalls) // a supplier write
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // ADR 0027: cancellations and refunds; a refund is approved by a different person (maker-checker).
        group.MapPost("/{orderId:guid}/refund-cases", AdminRefundEndpoints.Open)
            .WithName("OpenRefundCase")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.RefundsRequest))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        // ADR 0037 (CUS-18): what cancelling an item would refund now; every quote of a flight is a supplier read.
        group.MapGet("/{orderId:guid}/refund-quote", AdminRefundEndpoints.Quote)
            .WithName("QuoteRefund")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.RefundsRequest))
            .RequireRateLimiting(RateLimitPolicies.SupplierCalls)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapGet("/{orderId:guid}/refund-cases", AdminRefundEndpoints.ForOrder)
            .WithName("ListOrderRefundCases")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.OrdersRead))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // ADR 0029: customers' cancellation requests: completed by opening the cancellation case, or declined.
        var cancellations = endpoints.MapGroup("/cancellation-requests").WithTags("Cancellation requests (staff)");
        cancellations.MapGet("/", CancellationRequestEndpoints.Open)
            .WithName("ListOpenCancellationRequests")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.RefundsRequest))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        cancellations.MapPost("/{requestId:guid}/decline", CancellationRequestEndpoints.Decline)
            .WithName("DeclineCancellationRequest")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.RefundsRequest))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        var refunds = endpoints.MapGroup("/refund-cases").WithTags("Refunds (staff)");
        refunds.MapGet("/", AdminRefundEndpoints.Pending)
            .WithName("ListPendingRefundCases")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.RefundsApprove))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        refunds.MapPost("/{caseId:guid}/decision", AdminRefundEndpoints.Decide)
            .WithName("DecideRefundCase")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.RefundsApprove))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        refunds.MapPost("/{caseId:guid}/supplier-refund", AdminRefundEndpoints.StateSupplierRefund)
            .WithName("StateSupplierRefund")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.RefundsRequest))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        refunds.MapPost("/{caseId:guid}/withdrawal", AdminRefundEndpoints.Withdraw)
            .WithName("WithdrawRefundCase")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.RefundsRequest))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // ADR 0040: the Orders outbox's dead letters (never their payload), and their replay with a ticket reference (audited).
        var outbox = endpoints.MapGroup("/outbox/orders").WithTags("Outbox (staff)");
        outbox.MapGet("/dead-letters", OrdersOutboxEndpoints.List)
            .WithName("ListOrdersOutboxDeadLetters")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.OutboxRead))
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        outbox.MapPost("/dead-letters/{messageId:guid}/replay", OrdersOutboxEndpoints.Replay)
            .WithName("ReplayOrdersOutboxDeadLetter")
            .RequireAuthorization(StaffIdentity.PolicyFor(StaffPermissions.OutboxReplay))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return endpoints;
    }

    /// <summary>
    /// The Worker's Orders jobs (ADR 0007): dispatching the Orders outbox, expiring orders whose offer lapsed before
    /// payment, and looking up bookings whose outcome is unknown. Never registered in the Api.
    /// </summary>
    public static IServiceCollection AddOrdersBackgroundJobs(this IServiceCollection services)
    {
        services.AddScoped<ExpireUnpaidOrderHandler>();
        services.AddBackgroundJob<ReconcileBookingsJob, OrdersDbContext>(ReconcileBookingsJob.Name, TimeSpan.FromSeconds(30));
        services.AddBackgroundJob<WatchTicketingJob, OrdersDbContext>(WatchTicketingJob.Name, TimeSpan.FromSeconds(30)); // ADR 0036
        services.AddOutboxDispatcher<OrdersDbContext>(OrdersOutboxJobName, TimeSpan.FromSeconds(5));
        services.AddBackgroundJob<ExpireUnpaidOrdersJob, OrdersDbContext>(ExpireUnpaidOrdersJob.Name, TimeSpan.FromMinutes(1));
        services.AddIntegrationEventHandler<TravelBooking.Modules.Payments.Contracts.PaymentRefundSettled, PaymentRefundSettledHandler>(); // ADR 0027
        services.AddBackgroundJob<WatchRefundCasesJob, OrdersDbContext>(WatchRefundCasesJob.Name, TimeSpan.FromHours(1));
        services.AddProcessedMessagePurge<OrdersDbContext>("orders.purge-processed-messages");
        return services;
    }

    internal const string OrdersOutboxJobName = "orders.outbox";

    /// <summary>The key of the Orders outbox's dead letters (ADR 0040).</summary>
    internal const string OutboxKey = "orders";
}
