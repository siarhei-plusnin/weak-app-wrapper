using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using WeakAppWrapper.Contracts.Messages;
using WeakAppWrapper.Persistence.Domain;
using WeakAppWrapper.Processor.Application;
using WeakAppWrapper.Processor.Application.Persistence;
using WeakAppWrapper.Processor.Configuration;
using WeakAppWrapper.Processor.Infrastructure.Outbox;
using Xunit;

namespace WeakAppWrapper.Processor.Tests;

public sealed class ProcessedReadingsOutboxWorkerTests
{
    [Fact]
    public async Task PublishFailureSchedulesAnotherAttempt()
    {
        OutboxMessage outboxMessage = CreateOutboxMessage();
        IProcessedReadingsOutboxStore store = CreateStore(outboxMessage);
        IProcessingEventPublisher publisher = Substitute.For<IProcessingEventPublisher>();
        publisher
            .PublishProcessedAsync(Arg.Any<ProcessedReadingMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(new InvalidOperationException("Kafka is unavailable")));
        var options = new OutboxConfiguration();
        ProcessedReadingsOutboxWorker worker = CreateWorker(store, publisher, options);

        await worker.PublishAvailableMessagesAsync(options, CancellationToken.None);

        await store
            .Received(1)
            .MarkFailedAsync(
                outboxMessage.Id,
                Arg.Any<string>(),
                Arg.Is<DateTimeOffset>(nextAttempt => nextAttempt > DateTimeOffset.UtcNow),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task SuccessfulPublishMarksOutboxMessagePublished()
    {
        OutboxMessage outboxMessage = CreateOutboxMessage();
        IProcessedReadingsOutboxStore store = CreateStore(outboxMessage);
        IProcessingEventPublisher publisher = Substitute.For<IProcessingEventPublisher>();
        var options = new OutboxConfiguration();
        ProcessedReadingsOutboxWorker worker = CreateWorker(store, publisher, options);

        await worker.PublishAvailableMessagesAsync(options, CancellationToken.None);

        await publisher
            .Received(1)
            .PublishProcessedAsync(Arg.Any<ProcessedReadingMessage>(), Arg.Any<CancellationToken>());
        await store
            .Received(1)
            .MarkPublishedAsync(outboxMessage.Id, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancellationAfterDeliveryDoesNotMarkOutboxMessagePublished()
    {
        OutboxMessage outboxMessage = CreateOutboxMessage();
        IProcessedReadingsOutboxStore store = CreateStore(outboxMessage);
        IProcessingEventPublisher publisher = Substitute.For<IProcessingEventPublisher>();
        using var cancellation = new CancellationTokenSource();
        publisher
            .PublishProcessedAsync(Arg.Any<ProcessedReadingMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cancellation.Cancel();
                return Task.CompletedTask;
            });
        var options = new OutboxConfiguration();
        ProcessedReadingsOutboxWorker worker = CreateWorker(store, publisher, options);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            worker.PublishAvailableMessagesAsync(options, cancellation.Token)
        );

        await store
            .DidNotReceive()
            .MarkPublishedAsync(Arg.Any<Guid>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FailureRecordingFailureStopsTheCurrentBatch()
    {
        OutboxMessage first = CreateOutboxMessage();
        OutboxMessage second = CreateOutboxMessage();
        IProcessedReadingsOutboxStore store = Substitute.For<IProcessedReadingsOutboxStore>();
        store
            .GetPendingAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<OutboxMessage>>(new[] { first, second }));
        store
            .MarkFailedAsync(
                Arg.Any<Guid>(),
                Arg.Any<string>(),
                Arg.Any<DateTimeOffset>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(Task.FromException(new InvalidOperationException("Database unavailable")));
        IProcessingEventPublisher publisher = Substitute.For<IProcessingEventPublisher>();
        publisher
            .PublishProcessedAsync(Arg.Any<ProcessedReadingMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("Kafka unavailable")));
        var options = new OutboxConfiguration();
        ProcessedReadingsOutboxWorker worker = CreateWorker(store, publisher, options);

        await worker.PublishAvailableMessagesAsync(options, CancellationToken.None);

        await publisher
            .Received(1)
            .PublishProcessedAsync(Arg.Any<ProcessedReadingMessage>(), Arg.Any<CancellationToken>());
    }

    private static OutboxMessage CreateOutboxMessage() =>
        new()
        {
            Id = Guid.NewGuid(),
            EventType = "readings.processed",
            MessageKey = Guid.NewGuid().ToString("D"),
            CorrelationId = "poll-1",
            Payload = JsonSerializer.Serialize(
                new ProcessedReadingMessage(
                    1,
                    Guid.NewGuid().ToString("D"),
                    "poll-1",
                    Guid.NewGuid(),
                    0,
                    "weakapp",
                    "energy",
                    "Office",
                    "Office",
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow,
                    JsonSerializer.SerializeToElement(new { energy = 1.0 })
                )
            ),
        };

    private static IProcessedReadingsOutboxStore CreateStore(OutboxMessage message)
    {
        IProcessedReadingsOutboxStore store = Substitute.For<IProcessedReadingsOutboxStore>();
        store
            .GetPendingAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<OutboxMessage>>(new[] { message }));
        store
            .MarkPublishedAsync(Arg.Any<Guid>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        store
            .MarkFailedAsync(
                Arg.Any<Guid>(),
                Arg.Any<string>(),
                Arg.Any<DateTimeOffset>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(Task.CompletedTask);
        return store;
    }

    private static ProcessedReadingsOutboxWorker CreateWorker(
        IProcessedReadingsOutboxStore store,
        IProcessingEventPublisher publisher,
        OutboxConfiguration configuration
    )
    {
        IServiceProvider serviceProvider = Substitute.For<IServiceProvider>();
        serviceProvider.GetService(typeof(IProcessedReadingsOutboxStore)).Returns(store);
        IServiceScope scope = Substitute.For<IServiceScope>();
        scope.ServiceProvider.Returns(serviceProvider);
        IServiceScopeFactory scopeFactory = Substitute.For<IServiceScopeFactory>();
        scopeFactory.CreateScope().Returns(scope);
        IOptionsMonitor<OutboxConfiguration> options = Substitute.For<IOptionsMonitor<OutboxConfiguration>>();
        options.CurrentValue.Returns(configuration);
        return new ProcessedReadingsOutboxWorker(
            publisher,
            scopeFactory,
            options,
            NullLogger<ProcessedReadingsOutboxWorker>.Instance
        );
    }
}
