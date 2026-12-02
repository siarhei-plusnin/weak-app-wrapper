using WeakAppWrapper.Ingestor.Configuration;

namespace WeakAppWrapper.Ingestor.Tests;

internal static class TestConfiguration
{
    internal static WeakAppConfiguration CreateWeakApp(
        int maxResponseBytes = WeakAppConfiguration.DefaultMaxResponseBytes,
        int maxRetries = 0,
        int delaySeconds = 1,
        int maxDelaySeconds = 30,
        int timeoutSeconds = 10,
        string apiKey = "test-api-key"
    ) =>
        new()
        {
            BaseUrl = "http://localhost:8080",
            ApiKey = apiKey,
            TimeoutSeconds = timeoutSeconds,
            MaxResponseBytes = maxResponseBytes,
            Retry = new WeakAppRetryConfiguration
            {
                MaxRetries = maxRetries,
                DelaySeconds = delaySeconds,
                MaxDelaySeconds = maxDelaySeconds,
            },
        };

    internal static IngestorConfiguration CreateIngestor(
        int pollIntervalSeconds = 30,
        int publicationRetryDelayMilliseconds = IngestorConfiguration.DefaultPublicationRetryDelayMilliseconds,
        int publicationMaxDelayMilliseconds = IngestorConfiguration.DefaultPublicationMaxDelayMilliseconds
    ) =>
        new()
        {
            PollIntervalSeconds = pollIntervalSeconds,
            PublicationRetryDelayMilliseconds = publicationRetryDelayMilliseconds,
            PublicationMaxDelayMilliseconds = publicationMaxDelayMilliseconds,
        };

    internal static KafkaConfiguration CreateKafka(
        string bootstrapServers = "localhost:9092",
        int deliveryTimeoutMilliseconds = KafkaConfiguration.DefaultProducerDeliveryTimeoutMilliseconds
    ) =>
        new()
        {
            BootstrapServers = bootstrapServers,
            Topic = "weakapp.meters.raw",
            ClientId = "ingestor-tests",
            ProducerDeliveryTimeoutMilliseconds = deliveryTimeoutMilliseconds,
        };
}
