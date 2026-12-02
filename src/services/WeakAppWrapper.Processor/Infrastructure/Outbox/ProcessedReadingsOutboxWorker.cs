using System.Text.Json;
using Microsoft.Extensions.Options;
using WeakAppWrapper.Contracts.Messages;
using WeakAppWrapper.Persistence.Domain;
using WeakAppWrapper.Processor.Application;
using WeakAppWrapper.Processor.Application.Persistence;
using WeakAppWrapper.Processor.Configuration;

namespace WeakAppWrapper.Processor.Infrastructure.Outbox;

public sealed class ProcessedReadingsOutboxWorker(
    IProcessingEventPublisher eventPublisher,
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<OutboxConfiguration> outboxOptions,
    ILogger<ProcessedReadingsOutboxWorker> logger
) : BackgroundService
{
    private static readonly TimeSpan s_retentionSweepInterval = TimeSpan.FromHours(1);

    private DateTimeOffset _nextRetentionSweepAt = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            OutboxConfiguration options = outboxOptions.CurrentValue;

            try
            {
                await PublishAvailableMessagesAsync(options, stoppingToken);
                await DeleteOldPublishedMessagesIfDueAsync(options, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.OutboxPollingCycleFailed(exception);
                if (await TryDelayAsync(TimeSpan.FromSeconds(options.RetryDelaySeconds), stoppingToken))
                {
                    return;
                }

                continue;
            }

            if (await TryDelayAsync(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken))
            {
                return;
            }
        }
    }

    internal async Task PublishAvailableMessagesAsync(OutboxConfiguration options, CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        IProcessedReadingsOutboxStore outboxStore =
            scope.ServiceProvider.GetRequiredService<IProcessedReadingsOutboxStore>();

        IReadOnlyList<OutboxMessage> messages = await outboxStore.GetPendingAsync(options.BatchSize, cancellationToken);

        foreach (OutboxMessage outboxMessage in messages)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                ProcessedReadingMessage message = JsonSerializer.Deserialize<ProcessedReadingMessage>(
                    outboxMessage.Payload
                ) ?? throw new InvalidOperationException("Outbox payload deserialized to null");

                await eventPublisher.PublishProcessedAsync(message, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                await outboxStore.MarkPublishedAsync(outboxMessage.Id, DateTimeOffset.UtcNow, cancellationToken);
                logger.PublishedProcessedReadingOutboxMessage(outboxMessage.Id, outboxMessage.MessageKey);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.FailedProcessedReadingOutboxMessage(exception, outboxMessage.Id);
                if (!await RecordFailureSafelyAsync(outboxStore, outboxMessage, options, exception, cancellationToken))
                {
                    break;
                }
            }
        }
    }

    private async Task<bool> RecordFailureSafelyAsync(
        IProcessedReadingsOutboxStore outboxStore,
        OutboxMessage outboxMessage,
        OutboxConfiguration options,
        Exception exception,
        CancellationToken cancellationToken
    )
    {
        try
        {
            int nextAttempt = outboxMessage.AttemptCount + 1;
            TimeSpan delay = CalculateRetryDelay(options, nextAttempt);
            await outboxStore.MarkFailedAsync(
                outboxMessage.Id,
                exception.Message,
                DateTimeOffset.UtcNow + delay,
                cancellationToken
            );

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception recordingException)
        {
            logger.FailedToRecordOutboxFailure(recordingException, outboxMessage.Id);
            return false;
        }
    }

    private async Task DeleteOldPublishedMessagesIfDueAsync(
        OutboxConfiguration options,
        CancellationToken cancellationToken
    )
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (now < _nextRetentionSweepAt)
        {
            return;
        }

        DateTimeOffset cutoff = now - TimeSpan.FromDays(options.RetentionDays);
        using IServiceScope scope = scopeFactory.CreateScope();
        IProcessedReadingsOutboxStore outboxStore =
            scope.ServiceProvider.GetRequiredService<IProcessedReadingsOutboxStore>();
        int deleted = await outboxStore.DeletePublishedBeforeAsync(cutoff, cancellationToken);

        _nextRetentionSweepAt = now + s_retentionSweepInterval;

        if (deleted > 0)
        {
            logger.DeletedPublishedOutboxMessages(deleted, cutoff);
        }
    }

    private static TimeSpan CalculateRetryDelay(OutboxConfiguration options, int nextAttempt)
    {
        TimeSpan baseDelay = TimeSpan.FromSeconds(options.RetryDelaySeconds);
        TimeSpan maximumDelay = TimeSpan.FromSeconds(options.MaxRetryDelaySeconds);
        double delaySeconds = baseDelay.TotalSeconds * Math.Pow(2, nextAttempt - 1);
        return delaySeconds >= maximumDelay.TotalSeconds || double.IsInfinity(delaySeconds)
            ? maximumDelay
            : TimeSpan.FromSeconds(delaySeconds);
    }

    private static async Task<bool> TryDelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return true;
        }
    }
}

internal static partial class ProcessedReadingsOutboxWorkerLogs
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Published processed reading outbox message {OutboxMessageId} with key {MessageKey}"
    )]
    internal static partial void PublishedProcessedReadingOutboxMessage(
        this ILogger logger,
        Guid outboxMessageId,
        string messageKey
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to publish processed reading outbox message {OutboxMessageId}"
    )]
    internal static partial void FailedProcessedReadingOutboxMessage(
        this ILogger logger,
        Exception exception,
        Guid outboxMessageId
    );

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Failed to record an outbox publish failure for {OutboxMessageId}"
    )]
    internal static partial void FailedToRecordOutboxFailure(
        this ILogger logger,
        Exception exception,
        Guid outboxMessageId
    );

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox polling cycle failed")]
    internal static partial void OutboxPollingCycleFailed(this ILogger logger, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Deleted {Count} published outbox messages older than {Cutoff}"
    )]
    internal static partial void DeletedPublishedOutboxMessages(this ILogger logger, int count, DateTimeOffset cutoff);
}
