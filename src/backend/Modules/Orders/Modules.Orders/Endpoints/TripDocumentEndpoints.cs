using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Orders.Application;
using TravelBooking.Modules.Orders.Contracts;
using TravelBooking.Modules.Orders.Domain;

namespace TravelBooking.Modules.Orders.Endpoints;

/// <summary>
/// The customer's travel documents (CUS-16, ADR 0053): download them, or have them emailed again. The customer comes from
/// the validated token or session only; another customer's order is not found.
/// </summary>
internal static class TripDocumentEndpoints
{
    private const string _idempotencyKeyHeader = "Idempotency-Key";

    public static async Task<Results<FileContentHttpResult, ProblemHttpResult>> Download(
        Guid orderId, ClaimsPrincipal user, HttpContext http, TripDocumentQuery query, CancellationToken cancellationToken)
    {
        var (outcome, document) = await query.RenderOwnedAsync(orderId, user.CustomerId()!, cancellationToken);
        if (document is null)
        {
            return outcome switch
            {
                TripDocumentOutcome.NotFound => NotFound(),
                TripDocumentOutcome.NoDocuments => NoDocuments(),
                _ => Problem(StatusCodes.Status409Conflict, "documents-unavailable", "We cannot prepare your documents right now. Your booking is not affected."),
            };
        }

        // Personal data: kept by no cache, and opened as nothing but a PDF.
        http.Response.Headers.CacheControl = "no-store, private";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return TypedResults.File(document.Content, TripDocument.ContentType, document.FileName);
    }

    public static async Task<Results<Accepted<TripDocumentResendResponse>, ProblemHttpResult>> Resend(
        Guid orderId, [FromHeader(Name = _idempotencyKeyHeader)] string? idempotencyKey, ClaimsPrincipal user, HttpContext http,
        TripDocumentResendHandler handler, CancellationToken cancellationToken)
    {
        var (outcome, request) = await handler.RequestAsync(orderId, user.CustomerId()!, idempotencyKey, AuditSources.From(http).CorrelationId, cancellationToken);
        return outcome switch
        {
            TripDocumentResendOutcome.Done or TripDocumentResendOutcome.Replayed =>
                TypedResults.Accepted($"/api/v1/orders/{orderId}", TripDocumentResendResponse.From(request!)),
            TripDocumentResendOutcome.NotFound => NotFound(),
            TripDocumentResendOutcome.NoDocuments => NoDocuments(),
            TripDocumentResendOutcome.LimitReached => Problem(StatusCodes.Status429TooManyRequests, "resend-limit-reached",
                "We have already sent your documents again several times today. Download them here, or try again tomorrow."),
            TripDocumentResendOutcome.IdempotencyConflict => Problem(StatusCodes.Status409Conflict, "idempotency-conflict",
                "This idempotency key was already used for another request."),
            TripDocumentResendOutcome.Invalid => Problem(StatusCodes.Status400BadRequest, "idempotency-key-required",
                $"Send a unique {_idempotencyKeyHeader} header (1 to {CreateOrderHandler.MaxIdempotencyKeyLength} visible characters) and reuse it when retrying."),
            _ => Problem(StatusCodes.Status409Conflict, "concurrency-conflict", "It changed at the same time. Please try again."),
        };
    }

    private static ProblemHttpResult NotFound() => Problem(StatusCodes.Status404NotFound, "order-not-found", "This order was not found.");

    private static ProblemHttpResult NoDocuments() =>
        Problem(StatusCodes.Status409Conflict, "no-documents", "This order has no confirmed booking to make documents for.");

    private static ProblemHttpResult Problem(int status, string type, string title) => TypedResults.Problem(statusCode: status, type: type, title: title);
}

/// <summary>A recorded request to email the documents again; a repeated one answers the same.</summary>
internal sealed record TripDocumentResendResponse(Guid RequestId, DateTimeOffset RequestedAt)
{
    public static TripDocumentResendResponse From(TripDocumentResendRequest request) => new(request.Id, request.RequestedAt);
}
