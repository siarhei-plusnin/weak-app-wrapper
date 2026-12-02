using Microsoft.EntityFrameworkCore;
using WeakAppWrapper.Persistence.Domain;
using WeakAppWrapper.Persistence.Infrastructure.Persistence;
using WeakAppWrapper.Processor.Application.Persistence;
using WeakAppWrapper.Processor.Domain;

namespace WeakAppWrapper.Processor.Infrastructure.Persistence;

public sealed class EfProcessedReadingsOutboxStore(ApplicationDbContext dbContext) : IProcessedReadingsOutboxStore
{
    public async Task<IReadOnlyList<OutboxMessage>> GetPendingAsync(int batchSize, CancellationToken cancellationToken)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return await dbContext
            .OutboxMessages.Where(message =>
                message.EventType == OutboxEventTypes.ReadingsProcessed
                && message.PublishedAt == null
                && (message.NextAttemptAt == null || message.NextAttemptAt <= now)
            )
            .OrderBy(message => message.OccurredAt)
            .ThenBy(message => message.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);
    }

    public async Task MarkPublishedAsync(
        Guid outboxMessageId,
        DateTimeOffset publishedAt,
        CancellationToken cancellationToken
    )
    {
        OutboxMessage message = await FindMessageAsync(outboxMessageId, cancellationToken);
        message.PublishedAt = publishedAt;
        message.LastError = null;
        message.NextAttemptAt = null;

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkFailedAsync(
        Guid outboxMessageId,
        string errorMessage,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken
    )
    {
        OutboxMessage message = await FindMessageAsync(outboxMessageId, cancellationToken);
        message.AttemptCount++;
        message.LastError = Truncate(errorMessage);
        message.NextAttemptAt = nextAttemptAt;

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> DeletePublishedBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken) =>
        await dbContext
            .OutboxMessages.Where(message =>
                message.EventType == OutboxEventTypes.ReadingsProcessed
                && message.PublishedAt != null
                && message.PublishedAt < cutoff
            )
            .ExecuteDeleteAsync(cancellationToken);

    private async Task<OutboxMessage> FindMessageAsync(Guid outboxMessageId, CancellationToken cancellationToken) =>
        await dbContext.OutboxMessages.SingleAsync(message => message.Id == outboxMessageId, cancellationToken);

    private static string Truncate(string value) => value.Length > 2_000 ? value[..2_000] : value;
}
