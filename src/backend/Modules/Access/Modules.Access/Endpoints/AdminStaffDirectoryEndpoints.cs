using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TravelBooking.BuildingBlocks.Audit;
using TravelBooking.BuildingBlocks.Http;
using TravelBooking.Modules.Access.Application;
using TravelBooking.Modules.Access.Domain;

namespace TravelBooking.Modules.Access.Endpoints;

/// <summary>
/// Set (or, with no sign, clear) a staff member's Amadeus sign (2 to 8 letters or digits), with a ticket reference. A PUT:
/// setting the same sign again changes nothing.
/// </summary>
public sealed class AmadeusSignRequest
{
    [StringLength(StaffMember.MaxAmadeusSignLength, MinimumLength = 2)]
    public string? Sign { get; init; }

    [Required]
    [StringLength(AuditReasons.MaxLength, MinimumLength = 3)]
    public string? Reason { get; init; }
}

/// <summary>
/// The staff directory (BO-1). Thin: the acting staff member comes from the validated staff token or session only. Names
/// and emails are PII: returned to staff with <c>access.staff.read</c>, never logged or audited.
/// </summary>
internal static class AdminStaffDirectoryEndpoints
{
    public const int MaxPageSize = 100;

    // Oldest first; the cursor is the last member's creation time (ticks) and id.
    public static async Task<Results<Ok<StaffDirectoryPage>, ProblemHttpResult>> List(
        IStaffStore store, CancellationToken cancellationToken, int limit = 50, string? cursor = null)
    {
        if (limit is < 1 or > MaxPageSize)
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid-query", $"limit is 1 to {MaxPageSize}.");
        }

        (DateTimeOffset, Guid)? after = null;
        if (cursor is not null)
        {
            var parts = cursor.Split('_');
            if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks > DateTimeOffset.MaxValue.UtcTicks || !Guid.TryParseExact(parts[1], "N", out var id))
            {
                return Problem(StatusCodes.Status400BadRequest, "invalid-cursor", "The cursor is not valid.");
            }

            after = (new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }

        var page = await store.ListAsync(after, limit, cancellationToken);
        var next = page.Count == limit ? $"{page[^1].CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}_{page[^1].Id:N}" : null;
        return TypedResults.Ok(new StaffDirectoryPage([.. page.Select(StaffDirectoryEntry.From)], next));
    }

    public static async Task<Results<Ok<StaffDirectoryEntry>, ProblemHttpResult>> SetAmadeusSign(
        Guid staffId, AmadeusSignRequest request, ClaimsPrincipal user, HttpContext http, StaffDirectoryHandler handler, CancellationToken cancellationToken)
    {
        if (user.StaffId() is not { } actorId || user.AccountObjectId() is not { Length: > 0 } objectId)
        {
            return Problem(StatusCodes.Status403Forbidden, "staff-account-required", "A staff account is required.");
        }

        var result = await handler.SetAmadeusSignAsync(staffId, request.Sign, request.Reason!, new StaffActor(actorId, objectId), AuditSources.From(http), cancellationToken);
        return result.IsSuccess
            ? TypedResults.Ok(StaffDirectoryEntry.From(result.Value))
            : result.Error switch
            {
                StaffDirectoryFailure.NotFound => Problem(StatusCodes.Status404NotFound, "staff-member-not-found", "This staff member was not found."),
                StaffDirectoryFailure.SignTaken => Problem(StatusCodes.Status409Conflict, "amadeus-sign-taken", "Another staff member has this Amadeus sign."),
                StaffDirectoryFailure.Conflict => Problem(StatusCodes.Status409Conflict, "concurrency-conflict", "It changed at the same time. Try again."),
                _ => Problem(StatusCodes.Status400BadRequest, "invalid-request",
                    "The sign is 2 to 8 letters or digits; give a ticket reference (3 to 200 letters, digits, spaces or . _ : / # -)."),
            };
    }

    private static ProblemHttpResult Problem(int status, string type, string title) => TypedResults.Problem(statusCode: status, type: type, title: title);
}

internal sealed record StaffDirectoryPage(IReadOnlyList<StaffDirectoryEntry> Staff, string? NextCursor);

/// <param name="StaffId">Our staff id ("N" format), as in "staff:{id}" on timelines and audit entries.</param>
/// <param name="DisplayName">PII: the name from the last sign-in; null until one gave it.</param>
/// <param name="Email">PII: the email from the last sign-in; null until one gave it.</param>
/// <param name="AmadeusSign">Internal: set by an Administrator.</param>
internal sealed record StaffDirectoryEntry(
    string StaffId, string? DisplayName, string? Email, string? AmadeusSign, DateTimeOffset CreatedAt, DateTimeOffset? ProfileUpdatedAt)
{
    public static StaffDirectoryEntry From(StaffMember member) =>
        new(member.StaffId, member.DisplayName, member.Email, member.AmadeusSign, member.CreatedAt, member.ProfileUpdatedAt);
}
