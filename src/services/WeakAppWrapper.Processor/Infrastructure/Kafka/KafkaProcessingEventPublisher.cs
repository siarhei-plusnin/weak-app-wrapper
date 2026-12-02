using KafkaFlow.Producers;
using Microsoft.Extensions.Options;
using WeakAppWrapper.Contracts.Messages;
using WeakAppWrapper.Processor.Application;
using WeakAppWrapper.Processor.Configuration;

namespace WeakAppWrapper.Processor.Infrastructure.Kafka;

public sealed class KafkaProcessingEventPublisher(
    IProducerAccessor producerAccessor,
    IOptionsMonitor<KafkaConfiguration> kafkaOptions
) : IProcessingEventPublisher
{
    internal const string ProcessedProducerName = "processed-readings";
    internal const string RawDeadLetterProducerName = "raw-dead-letters";

    public async Task PublishProcessedAsync(ProcessedReadingMessage message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task publishTask = producerAccessor
            .GetProducer(ProcessedProducerName)
            .ProduceAsync(kafkaOptions.CurrentValue.ProcessedTopic, message.ReadingId.ToString("D"), message);
        ObservePublicationFault(publishTask);
        await publishTask.WaitAsync(cancellationToken);
    }

    public async Task PublishRawDeadLetterAsync(
        RawMessageDeadLetterMessage message,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task publishTask = producerAccessor
            .GetProducer(RawDeadLetterProducerName)
            .ProduceAsync(kafkaOptions.CurrentValue.RawDeadLetterTopic, message.SourceMessageId, message);
        ObservePublicationFault(publishTask);
        await publishTask.WaitAsync(cancellationToken);
    }

    private static void ObservePublicationFault(Task publication) =>
        _ = publication.ContinueWith(
            completed =>
            {
                _ = completed.Exception;
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
}
