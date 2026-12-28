using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TravelBooking.BuildingBlocks.Audit;

namespace TravelBooking.BuildingBlocks.Background.Persistence;

/// <summary>
/// An outbox message given up on after <see cref="OutboxDispatcher{TContext}.MaxAttempts"/> attempts (ADR 0040), as staff
/// see it: ids, its event type, when and how often it failed, and the exception type of the last attempt. Never its
/// payload (it may carry amounts and references only, but staff do not need it to decide).
/// </summary>
/// <param name="OrderId">The order the event is about, when its payload names one.</param>
public sealed record OutboxDeadLetter(
    Guid MessageId, string Type, DateTimeOffset OccurredAt, DateTimeOffset FailedAt, int Attempts, string? LastError, string? CorrelationId, Guid? OrderId);

/// <param name="NextCursor">The cursor for the next page; null on the last one.</param>
public sealed record OutboxDeadLetterPage(IReadOnlyList<OutboxDeadLetter> Messages, string? NextCursor);

/// <summary>A replayed dead letter: it is pending again, and the module's outbox job delivers it from <paramref name="NextAttemptAt"/>.</summary>
public sealed record OutboxReplayResult(Guid MessageId, string Type, DateTimeOffset NextAttemptAt);

public enum OutboxReplayFailureKind
{
    InvalidRequest,
    NotFound,

    /// <summary>The message is not given up on (pending again, or delivered): nothing was changed.</summary>
    NotDeadLettered,
}

/// <param name="State">For <see cref="OutboxReplayFailureKind.NotDeadLettered"/>: Pending or Processed.</param>
public sealed record OutboxReplayFailure(OutboxReplayFailureKind Kind, string? State = null);

/// <summary>
/// One module's outbox dead letters (ADR 0040), as its endpoints use them: registered per module as a keyed service
/// (the module's outbox key), so an endpoint never touches the module's DbContext.
/// </summary>
public interface IOutboxDeadLetters
{
    Task<OutboxDeadLetterPage> ListAsync(int limit, (DateTimeOffset FailedAt, Guid Id)? after, CancellationToken cancellationToken);

    /// <summary>How many messages are given up on (BO-1: the operations dashboard).</summary>
    Task<int> CountAsync(CancellationToken cancellationToken);

    Task<Result<OutboxReplayResult, OutboxReplayFailure>> ReplayAsync(Guid messageId, string staffId, string reason, AuditSource source, CancellationToken cancellationToken);
}

/// <summary>The dead-letter list's paging (ADR 0040): oldest given up first, by (FailedAt, Id).</summary>
public static class OutboxDeadLetterPages
{
    public const int MaxPageSize = 50;

    /// <summary>The cursor of a page after <paramref name="last"/>: its failure time (UTC ticks) and id.</summary>
    public static string Cursor(OutboxDeadLetter last) => $"{last.FailedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}_{last.MessageId:N}";

    public static bool TryParseCursor(string? cursor, out (DateTimeOffset FailedAt, Guid Id)? after)
    {
        after = null;
        if (cursor is null)
        {
            return true;
        }

        var parts = cursor.Split('_');
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTimeOffset.MaxValue.UtcTicks || !Guid.TryParseExact(parts[1], "N", out var id))
        {
            return false;
        }

        after = (new DateTimeOffset(ticks, TimeSpan.Zero), id);
        return true;
    }
}

/// <summary>
/// The dead letters of one module's outbox (ADR 0040), in that module's own schema: a list for staff, and a replay that
/// makes a given-up message pending again. The replay is one conditional update (only a message still given up on), so a
/// dead letter is replayed at most once however many staff ask at the same time, and its audit entry is written in the
/// same transaction. Re-delivery is safe because every handler is deduplicated by its inbox or a unique constraint.
/// </summary>
public sealed class OutboxDeadLetters<TContext>(TContext db, TimeProvider timeProvider) : IOutboxDeadLetters
    where TContext : DbContext
{
    public const string ReplayAction = "outbox.replay";
    public const int MaxStaffIdLength = 64;

    /// <summary>Dead letters oldest first (by when they were given up on), after <paramref name="after"/>.</summary>
    public async Task<OutboxDeadLetterPage> ListAsync(int limit, (DateTimeOffset FailedAt, Guid Id)? after, CancellationToken cancellationToken)
    {
        var query = db.Set<OutboxMessage>().AsNoTracking().Where(m => m.FailedAt != null && m.ProcessedAt == null);
        if (after is { } cursor)
        {
            query = query.Where(m => m.FailedAt > cursor.FailedAt || (m.FailedAt == cursor.FailedAt && m.Id.CompareTo(cursor.Id) > 0));
        }

        var rows = await query.OrderBy(m => m.FailedAt).ThenBy(m => m.Id).Take(limit)
            .Select(m => new { m.Id, m.Type, m.OccurredAt, FailedAt = m.FailedAt!.Value, m.Attempts, m.LastError, m.CorrelationId, m.Payload })
            .ToListAsync(cancellationToken);
        var messages = rows.Select(m => new OutboxDeadLetter(m.Id, m.Type, m.OccurredAt, m.FailedAt, m.Attempts, m.LastError, m.CorrelationId, OrderIdOf(m.Payload))).ToList();
        var next = messages.Count == limit ? OutboxDeadLetterPages.Cursor(messages[^1]) : null;
        return new OutboxDeadLetterPage(messages, next);
    }

    public Task<int> CountAsync(CancellationToken cancellationToken) =>
        db.Set<OutboxMessage>().AsNoTracking().CountAsync(m => m.FailedAt != null && m.ProcessedAt == null, cancellationToken);

    /// <summary>
    /// Makes a dead letter pending again (attempts reset, due now; its last error is kept), with the staff member's ticket
    /// reference on the audit entry, in one transaction. Only a message still given up on: a repeat is NotDeadLettered.
    /// </summary>
    public async Task<Result<OutboxReplayResult, OutboxReplayFailure>> ReplayAsync(
        Guid messageId, string staffId, string reason, AuditSource source, CancellationToken cancellationToken)
    {
        if (!AuditReasons.IsValid(reason) || staffId is not { Length: > 0 and <= MaxStaffIdLength })
        {
            return Failure(OutboxReplayFailureKind.InvalidRequest);
        }

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); // a retried attempt starts from nothing tracked
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var before = await db.Set<OutboxMessage>().AsNoTracking().Where(m => m.Id == messageId)
                .Select(m => new { m.Type, m.Attempts, m.LastError, m.FailedAt, m.ProcessedAt })
                .SingleOrDefaultAsync(cancellationToken);
            if (before is null)
            {
                return Failure(OutboxReplayFailureKind.NotFound);
            }

            var now = timeProvider.GetUtcNow();
            var replayed = await db.Set<OutboxMessage>()
                .Where(m => m.Id == messageId && m.FailedAt != null && m.ProcessedAt == null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(m => m.FailedAt, (DateTimeOffset?)null)
                    .SetProperty(m => m.Attempts, 0)
                    .SetProperty(m => m.NextAttemptAt, now), cancellationToken);
            if (replayed == 0)
            {
                // Replayed (or delivered) by someone else meanwhile: what it is now, read after the update lost.
                var processed = await db.Set<OutboxMessage>().AsNoTracking().Where(m => m.Id == messageId).Select(m => m.ProcessedAt).SingleOrDefaultAsync(cancellationToken);
                return Failure(OutboxReplayFailureKind.NotDeadLettered, processed is null ? "Pending" : "Processed");
            }

            db.Set<AuditEntry>().Add(AuditEntry.For(source, now, $"staff:{staffId}", ReplayAction, $"outbox-message:{messageId}",
                $"Failed after {before.Attempts} attempts ({before.LastError ?? "no error recorded"}) {before.Type}", $"Replayed; {reason}"));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Result<OutboxReplayResult, OutboxReplayFailure>.Success(new OutboxReplayResult(messageId, before.Type, now));
        });
    }

    // Events about an order carry its id as "orderId" (camelCase, JsonSerializerOptions.Web); any other payload has none.
    private static Guid? OrderIdOf(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("orderId", out var orderId) && orderId.ValueKind == JsonValueKind.String
                && orderId.TryGetGuid(out var id) ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Result<OutboxReplayResult, OutboxReplayFailure> Failure(OutboxReplayFailureKind kind, string? state = null) =>
        Result<OutboxReplayResult, OutboxReplayFailure>.Failure(new OutboxReplayFailure(kind, state));
}
