using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Background.Persistence;
using TravelBooking.BuildingBlocks.Http;

namespace TravelBooking.Modules.Payments.Endpoints;

/// <summary>Why a staff member replays a dead-lettered Payments outbox message (ADR 0040): a ticket reference, never personal data.</summary>
public sealed class PaymentsOutboxReplayRequest
{
    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>
/// The Payments outbox's dead letters for staff (ADR 0040), over the module's own schema only: the list (never a payload) and a
/// replay, audited in the same transaction. Thin: the staff id comes from the validated staff token only.
/// </summary>
internal static class PaymentsOutboxEndpoints
{
    public static async Task<Results<Ok<OutboxDeadLetterPage>, ProblemHttpResult>> List(
        [FromKeyedServices(PaymentsModule.OutboxKey)] IOutboxDeadLetters deadLetters, CancellationToken cancellationToken, int limit = 20, string? cursor = null)
    {
        if (limit is < 1 or > OutboxDeadLetterPages.MaxPageSize)
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid-query", $"limit is 1 to {OutboxDeadLetterPages.MaxPageSize}.");
        }

        if (!OutboxDeadLetterPages.TryParseCursor(cursor, out var after))
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid-cursor", "The cursor is not valid.");
        }

        return TypedResults.Ok(await deadLetters.ListAsync(limit, after, cancellationToken));
    }

    public static async Task<Results<Accepted<OutboxReplayResult>, ProblemHttpResult>> Replay(
        Guid messageId, PaymentsOutboxReplayRequest request, ClaimsPrincipal user, HttpContext http, [FromKeyedServices(PaymentsModule.OutboxKey)] IOutboxDeadLetters deadLetters,
        CancellationToken cancellationToken)
    {
        var result = await deadLetters.ReplayAsync(messageId, user.StaffId()!, request.Reason!, AuditSources.From(http), cancellationToken);
        if (result.IsSuccess)
        {
            return TypedResults.Accepted((string?)null, result.Value);
        }

        return result.Error.Kind switch
        {
            OutboxReplayFailureKind.NotFound => Problem(StatusCodes.Status404NotFound, "outbox-message-not-found", "This outbox message was not found."),
            OutboxReplayFailureKind.NotDeadLettered => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, type: "not-dead-lettered",
                title: "This message is not given up on: it was replayed or delivered already.",
                extensions: new Dictionary<string, object?> { ["state"] = result.Error.State }),
            _ => Problem(StatusCodes.Status400BadRequest, "invalid-request", "Give a ticket reference (3 to 200 letters, digits, spaces or . _ : / # -)."),
        };
    }

    private static ProblemHttpResult Problem(int status, string type, string title) => TypedResults.Problem(statusCode: status, type: type, title: title);
}
