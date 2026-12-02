using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Testcontainers.PostgreSql;
using WeakAppWrapper.Contracts.Messages;
using WeakAppWrapper.Persistence.Domain;
using WeakAppWrapper.Persistence.Infrastructure.Persistence;
using WeakAppWrapper.Processor.Application;
using WeakAppWrapper.Processor.Domain;
using WeakAppWrapper.Processor.Infrastructure.Persistence;
using Xunit;

namespace WeakAppWrapper.Processor.Tests;

public sealed class PersistenceIntegrationTests
{
    [Fact]
    public async Task ExactReplayIsIgnoredButChangedContentWithTheSameIdIsDeadLettered()
    {
        await using PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await postgres.StartAsync();
        await using ApplicationDbContext dbContext = CreateDbContext(postgres.GetConnectionString());
        await dbContext.Database.MigrateAsync();
        IProcessingEventPublisher publisher = Substitute.For<IProcessingEventPublisher>();
        publisher
            .PublishRawDeadLetterAsync(Arg.Any<RawMessageDeadLetterMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        var service = new WeakAppMetersProcessingService(
            dbContext,
            publisher,
            NullLogger<WeakAppMetersProcessingService>.Instance
        );
        DateTimeOffset fetchedAt = DateTimeOffset.UtcNow;
        var original = new WeakAppMetersPolledMessage(
            "poll-1",
            "weakapp",
            fetchedAt,
            JsonSerializer.SerializeToElement(
                new[]
                {
                    new
                    {
                        type = "energy",
                        name = "Office",
                        payload = new { energy = 1.0 },
                    },
                }
            )
        );

        await service.ProcessAsync(original, CancellationToken.None);
        await service.ProcessAsync(original, CancellationToken.None);
        Assert.Equal(1, await dbContext.Readings.CountAsync());
        Assert.Equal(1, await dbContext.OutboxMessages.CountAsync());
        await publisher
            .DidNotReceive()
            .PublishRawDeadLetterAsync(Arg.Any<RawMessageDeadLetterMessage>(), Arg.Any<CancellationToken>());

        var changed = new WeakAppMetersPolledMessage(
            original.MessageId,
            original.Source,
            original.FetchedAt,
            JsonSerializer.SerializeToElement(
                new[]
                {
                    new
                    {
                        type = "energy",
                        name = "Office",
                        payload = new { energy = 2.0 },
                    },
                }
            )
        );
        await service.ProcessAsync(changed, CancellationToken.None);

        Assert.Equal(1, await dbContext.Readings.CountAsync());
        Assert.Equal(1, await dbContext.OutboxMessages.CountAsync());
        await publisher
            .Received(1)
            .PublishRawDeadLetterAsync(Arg.Any<RawMessageDeadLetterMessage>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OutboxStoreSchedulesRetriesAndCleansOnlyPublishedRows()
    {
        await using PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await postgres.StartAsync();
        await using ApplicationDbContext dbContext = CreateDbContext(postgres.GetConnectionString());
        await dbContext.Database.MigrateAsync();
        var store = new EfProcessedReadingsOutboxStore(dbContext);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        OutboxMessage pending = CreateOutboxMessage(now);
        OutboxMessage future = CreateOutboxMessage(now);
        future.NextAttemptAt = now.AddMinutes(10);
        OutboxMessage published = CreateOutboxMessage(now.AddDays(-10));
        published.PublishedAt = now.AddDays(-10);
        OutboxMessage unpublishedOld = CreateOutboxMessage(now.AddDays(-10));
        dbContext.OutboxMessages.AddRange(pending, future, published, unpublishedOld);
        await dbContext.SaveChangesAsync();
        dbContext.ChangeTracker.Clear();

        IReadOnlyList<OutboxMessage> ready = await store.GetPendingAsync(50, CancellationToken.None);
        Assert.Equal(2, ready.Count);
        Assert.Contains(ready, message => message.Id == pending.Id);
        Assert.Contains(ready, message => message.Id == unpublishedOld.Id);

        DateTimeOffset nextAttempt = now.AddSeconds(30);
        await store.MarkFailedAsync(pending.Id, "Kafka unavailable", nextAttempt, CancellationToken.None);
        dbContext.ChangeTracker.Clear();
        OutboxMessage retried = await dbContext.OutboxMessages.SingleAsync(message => message.Id == pending.Id);
        Assert.Equal(1, retried.AttemptCount);
        Assert.NotNull(retried.NextAttemptAt);
        Assert.True(Math.Abs((retried.NextAttemptAt.Value - nextAttempt).TotalSeconds) < 1);

        int deleted = await store.DeletePublishedBeforeAsync(now.AddDays(-1), CancellationToken.None);
        Assert.Equal(1, deleted);
        Assert.Equal(3, await dbContext.OutboxMessages.CountAsync());
        Assert.False(await dbContext.OutboxMessages.AnyAsync(message => message.Id == published.Id));
    }

    private static ApplicationDbContext CreateDbContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.GetName().Name)
            )
            .Options;
        return new ApplicationDbContext(options);
    }

    private static OutboxMessage CreateOutboxMessage(DateTimeOffset occurredAt) =>
        new()
        {
            EventType = OutboxEventTypes.ReadingsProcessed,
            MessageKey = Guid.NewGuid().ToString("D"),
            CorrelationId = "poll-1",
            Payload = "{}",
            OccurredAt = occurredAt,
        };
}
