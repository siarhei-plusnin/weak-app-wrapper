using Confluent.Kafka;

namespace WeakAppWrapper.Ingestor.Configuration;

public class KafkaConfiguration
{
    internal const int DefaultProducerDeliveryTimeoutMilliseconds = 10_000;

    public const string SectionName = "Kafka";

    public required string BootstrapServers { get; init; }
    public required string Topic { get; init; }
    public required string ClientId { get; init; }
    public int ProducerDeliveryTimeoutMilliseconds { get; init; } = DefaultProducerDeliveryTimeoutMilliseconds;

    internal string[] GetBrokers() =>
        BootstrapServers?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    internal ProducerConfig CreateProducerConfig() =>
        new()
        {
            ClientId = ClientId,
            MessageTimeoutMs = ProducerDeliveryTimeoutMilliseconds,
            MessageSendMaxRetries = 3,
            EnableDeliveryReports = true,
        };
}
