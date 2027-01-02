using Microsoft.EntityFrameworkCore;

namespace TravelBooking.BuildingBlocks.Background.Persistence;

/// <summary>How long rows nobody needs any more are kept, and how they are deleted (ADR 0060).</summary>
public static class RowRetention
{
    /// <summary>Expired selections and processed messages (confirmed by the product owner, Q37).</summary>
    public static readonly TimeSpan Period = TimeSpan.FromDays(7);

    /// <summary>Rows per statement: small, so a delete never holds many locks.</summary>
    public const int BatchSize = 200;

    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);
}

/// <summary>
/// One module's outbox, asked which messages may still be delivered: pending, or given up on and still replayable by staff
/// at any age (ADR 0040). Registered with the outbox's dispatcher.
/// </summary>
public interface IUnfinishedMessages
{
    /// <summary>Those of <paramref name="messageIds"/> this outbox holds and has not processed.</summary>
    Task<IReadOnlyList<Guid>> FindAsync(IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken);
}

public sealed class UnfinishedMessages<TContext>(TContext db) : IUnfinishedMessages
    where TContext : DbContext
{
    public async Task<IReadOnlyList<Guid>> FindAsync(IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken) =>
        await db.Set<OutboxMessage>().AsNoTracking()
            .Where(m => messageIds.Contains(m.Id) && m.ProcessedAt == null)
            .Select(m => m.Id)
            .ToListAsync(cancellationToken);
}

/// <summary>
/// Deletes a module's processed messages after <see cref="RowRetention.Period"/> (ADR 0060). From its outbox: processed
/// ones only, never a pending or given-up one. From its inbox: a mark only when no outbox may still deliver its message,
/// because that mark is what makes a redelivery (even a replay months later) a no-op, for payments and refunds too.
/// </summary>
public sealed class PurgeProcessedMessagesJob<TContext>(TContext db, IEnumerable<IUnfinishedMessages> outboxes, TimeProvider timeProvider) : IBackgroundJob
    where TContext : DbContext
{
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var startedAt = timeProvider.GetUtcNow();
        var before = startedAt - RowRetention.Period;
        var deleted = 0;
        if (db.Model.FindEntityType(typeof(OutboxMessage)) is not null)
        {
            deleted += await PurgeOutboxAsync(startedAt, before, cancellationToken);
        }

        if (db.Model.FindEntityType(typeof(InboxMessage)) is not null)
        {
            deleted += await PurgeInboxAsync(startedAt, before, cancellationToken);
        }

        return deleted;
    }

    private async Task<int> PurgeOutboxAsync(DateTimeOffset startedAt, DateTimeOffset before, CancellationToken cancellationToken)
    {
        var deleted = 0;
        while (!BackgroundJobRun.IsOver(startedAt, timeProvider))
        {
            var batch = await db.Set<OutboxMessage>()
                .Where(m => m.ProcessedAt != null && m.ProcessedAt < before)
                .OrderBy(m => m.Id)
                .Take(RowRetention.BatchSize)
                .ExecuteDeleteAsync(cancellationToken);
            deleted += batch;
            if (batch < RowRetention.BatchSize)
            {
                break;
            }
        }

        return deleted;
    }

    private async Task<int> PurgeInboxAsync(DateTimeOffset startedAt, DateTimeOffset before, CancellationToken cancellationToken)
    {
        // Without an outbox to ask, whether a message may come again is unknown: keep every mark.
        if (!outboxes.Any())
        {
            return 0;
        }

        var deleted = 0;
        var after = Guid.Empty;
        while (!BackgroundJobRun.IsOver(startedAt, timeProvider))
        {
            var last = after;
            var ids = await db.Set<InboxMessage>().AsNoTracking()
                .Where(m => m.ProcessedAt < before && m.MessageId.CompareTo(last) > 0)
                .Select(m => m.MessageId)
                .Distinct()
                .OrderBy(id => id)
                .Take(RowRetention.BatchSize)
                .ToListAsync(cancellationToken);
            if (ids.Count == 0)
            {
                break;
            }

            var finished = ids.ToHashSet();
            foreach (var outbox in outboxes)
            {
                finished.ExceptWith(await outbox.FindAsync(ids, cancellationToken));
            }

            deleted += await db.Set<InboxMessage>()
                .Where(m => finished.Contains(m.MessageId) && m.ProcessedAt < before)
                .ExecuteDeleteAsync(cancellationToken);
            after = ids[^1];
        }

        return deleted;
    }
}
