using System.Text.Json;
using KafkaFlow;
using KafkaFlow.Producers;
using Microsoft.Extensions.Options;
using WeakAppWrapper.Contracts.Messages;
using WeakAppWrapper.Ingestor.Application;
using WeakAppWrapper.Ingestor.Configuration;

namespace WeakAppWrapper.Ingestor;

/// <summary>
/// Retains a fetched poll in memory across a bounded publication retry. This provides process-local retry, not crash durability.
/// </summary>
public sealed class WeakAppMetersIngestionWorker(
    IWeakAppMetersClient weakAppMetersClient,
    IProducerAccessor producerAccessor,
    IOptionsMonitor<IngestorConfiguration> ingestorOptions,
    IOptionsMonitor<KafkaConfiguration> kafkaOptions,
    ILogger<WeakAppMetersIngestionWorker> logger
) : BackgroundService
{
    internal const string KafkaProducerName = "weakapp-meters";
    private const string Source = "weakapp";
    private const int MaxPublicationAttempts = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        IngestorConfiguration options = ingestorOptions.CurrentValue;
        TimeSpan pollInterval = TimeSpan.FromSeconds(options.PollIntervalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            await PollAndPublishAsync(stoppingToken);

            try
            {
                await Task.Delay(pollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task PollAndPublishAsync(CancellationToken cancellationToken)
    {
        try
        {
            KafkaConfiguration kafka = kafkaOptions.CurrentValue;
            IMessageProducer producer = producerAccessor.GetProducer(KafkaProducerName);

            logger.PollingWeakAppMeters();
            string rawPayload = await weakAppMetersClient.QueryMetersAsync(cancellationToken);
            WeakAppMetersPolledMessage message = CreateEnvelope(rawPayload);

            if (!await PublishWithRetryAsync(producer, message, kafka, cancellationToken))
            {
                return;
            }

            logger.PublishedWeakAppMeters(message.MessageId, kafka.Topic);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.PollingOrPublishingFailed(exception);
        }
    }

    private static WeakAppMetersPolledMessage CreateEnvelope(string rawPayload)
    {
        string messageId = Guid.NewGuid().ToString("D");
        DateTimeOffset fetchedAt = DateTimeOffset.UtcNow;
        using JsonDocument document = JsonDocument.Parse(rawPayload);
        JsonElement payload = document.RootElement.Clone();

        return new WeakAppMetersPolledMessage(messageId, Source, fetchedAt, payload);
    }

    private async Task<bool> PublishWithRetryAsync(
        IMessageProducer producer,
        WeakAppMetersPolledMessage message,
        KafkaConfiguration kafka,
        CancellationToken cancellationToken
    )
    {
        IngestorConfiguration ingestor = ingestorOptions.CurrentValue;
        int failureNumber = 0;

        while (true)
        {
            try
            {
                await producer.ProduceAsync(kafka.Topic, message.MessageId, message);
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                failureNumber++;
                if (failureNumber >= MaxPublicationAttempts)
                {
                    logger.PublicationAbandoned(exception, message.MessageId, kafka.Topic, failureNumber);
                    return false;
                }

                TimeSpan retryDelay = GetPublicationRetryDelay(ingestor, failureNumber);
                logger.PublicationFailed(
                    exception,
                    message.MessageId,
                    kafka.Topic,
                    failureNumber,
                    retryDelay.TotalMilliseconds
                );

                await Task.Delay(retryDelay, cancellationToken);
            }
        }
    }

    private static TimeSpan GetPublicationRetryDelay(IngestorConfiguration ingestor, int failureNumber)
    {
        double delayMilliseconds = ingestor.PublicationRetryDelayMilliseconds * Math.Pow(2, failureNumber - 1);
        return TimeSpan.FromMilliseconds(Math.Min(delayMilliseconds, ingestor.PublicationMaxDelayMilliseconds));
    }
}

internal static partial class WeakAppMetersIngestionWorkerLogs
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Polling WeakApp meters")]
    internal static partial void PollingWeakAppMeters(this ILogger logger);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Published WeakApp meters message {MessageId} to Kafka topic {Topic}"
    )]
    internal static partial void PublishedWeakAppMeters(this ILogger logger, string messageId, string topic);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Kafka publication failed for WeakApp meters message {MessageId} on topic {Topic}; failure {FailureNumber}, retrying in {RetryDelayMilliseconds} ms"
    )]
    internal static partial void PublicationFailed(
        this ILogger logger,
        Exception exception,
        string messageId,
        string topic,
        int failureNumber,
        double retryDelayMilliseconds
    );

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Kafka publication abandoned for WeakApp meters message {MessageId} on topic {Topic} after {Attempts} attempts; skipping this poll"
    )]
    internal static partial void PublicationAbandoned(
        this ILogger logger,
        Exception exception,
        string messageId,
        string topic,
        int attempts
    );

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to poll or publish WeakApp meters")]
    internal static partial void PollingOrPublishingFailed(this ILogger logger, Exception exception);
}
