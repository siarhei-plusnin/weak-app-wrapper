using System.Text.Json;
using Confluent.Kafka;
using KafkaFlow;
using KafkaFlow.Serializer;
using WeakAppWrapper.Contracts.Messages;
using WeakAppWrapper.Persistence.Infrastructure.Persistence;
using WeakAppWrapper.Processor.Application;
using WeakAppWrapper.Processor.Application.Persistence;
using WeakAppWrapper.Processor.Configuration;
using WeakAppWrapper.Processor.Infrastructure.Kafka;
using WeakAppWrapper.Processor.Infrastructure.Outbox;
using WeakAppWrapper.Processor.Infrastructure.Persistence;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder
    .Services.AddOptions<KafkaConfiguration>()
    .Bind(builder.Configuration.GetSection(KafkaConfiguration.SectionName))
    .Validate(
        configuration => ParseBrokers(configuration.BootstrapServers).Length > 0,
        "Kafka:BootstrapServers must contain at least one broker"
    )
    .Validate(configuration => IsValidTopic(configuration.RawTopic), "Kafka:RawTopic is invalid")
    .Validate(configuration => IsValidTopic(configuration.RawDeadLetterTopic), "Kafka:RawDeadLetterTopic is invalid")
    .Validate(configuration => IsValidTopic(configuration.ProcessedTopic), "Kafka:ProcessedTopic is invalid")
    .Validate(
        configuration =>
            !string.Equals(configuration.RawTopic, configuration.RawDeadLetterTopic, StringComparison.Ordinal)
            && !string.Equals(configuration.RawTopic, configuration.ProcessedTopic, StringComparison.Ordinal)
            && !string.Equals(configuration.RawDeadLetterTopic, configuration.ProcessedTopic, StringComparison.Ordinal),
        "Kafka raw, raw-DLQ, and processed topics must be distinct"
    )
    .Validate(
        configuration => !string.IsNullOrWhiteSpace(configuration.ConsumerGroup),
        "Kafka:ConsumerGroup must be provided"
    )
    .Validate(
        configuration => !string.IsNullOrWhiteSpace(configuration.ConsumerName),
        "Kafka:ConsumerName must be provided"
    )
    .Validate(configuration => !string.IsNullOrWhiteSpace(configuration.ClientId), "Kafka:ClientId must be provided")
    .Validate(
        configuration => configuration.WorkersCount is > 0 and <= 100,
        "Kafka:WorkersCount must be between 1 and 100"
    )
    .Validate(
        configuration => configuration.BufferSize is > 0 and <= 100_000,
        "Kafka:BufferSize must be between 1 and 100000"
    )
    .Validate(
        configuration => configuration.ProducerTimeoutMs is > 0 and <= 300_000,
        "Kafka:ProducerTimeoutMs must be between 1 and 300000"
    )
    .ValidateOnStart();

builder
    .Services.AddOptions<OutboxConfiguration>()
    .Bind(builder.Configuration.GetSection(OutboxConfiguration.SectionName))
    .Validate(
        configuration => configuration.PollIntervalSeconds is > 0 and <= 4_294_967,
        "Outbox:PollIntervalSeconds must be between 1 and 4294967"
    )
    .Validate(
        configuration => configuration.BatchSize is > 0 and <= 10_000,
        "Outbox:BatchSize must be between 1 and 10000"
    )
    .Validate(
        configuration => configuration.RetryDelaySeconds is > 0 and <= 3_600,
        "Outbox:RetryDelaySeconds must be between 1 and 3600"
    )
    .Validate(
        configuration => configuration.MaxRetryDelaySeconds is > 0 and <= 86_400,
        "Outbox:MaxRetryDelaySeconds must be between 1 and 86400"
    )
    .Validate(
        configuration => configuration.MaxRetryDelaySeconds >= configuration.RetryDelaySeconds,
        "Outbox:MaxRetryDelaySeconds must be greater than or equal to RetryDelaySeconds"
    )
    .Validate(
        configuration => configuration.RetentionDays is > 0 and <= 365,
        "Outbox:RetentionDays must be between 1 and 365"
    )
    .ValidateOnStart();

string connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string is required");

KafkaConfiguration kafka = builder
    .Configuration.GetRequiredSection(KafkaConfiguration.SectionName)
    .Get<KafkaConfiguration>()
    ?? throw new InvalidOperationException("Kafka configuration section is required");

builder.Services.AddWeakAppPersistence(connectionString);

builder.Services.AddScoped<IProcessedReadingsOutboxStore, EfProcessedReadingsOutboxStore>();
builder.Services.AddSingleton<IProcessingEventPublisher, KafkaProcessingEventPublisher>();
builder.Services.AddScoped<WeakAppMetersProcessingService>();

builder.Services.AddKafkaFlowHostedService(kafkaFlow =>
    kafkaFlow.AddCluster(cluster =>
        cluster
            .WithBrokers(ParseBrokers(kafka.BootstrapServers))
            .CreateTopicIfNotExists(kafka.RawTopic, numberOfPartitions: 1, replicationFactor: 1)
            .CreateTopicIfNotExists(kafka.RawDeadLetterTopic, numberOfPartitions: 1, replicationFactor: 1)
            .CreateTopicIfNotExists(kafka.ProcessedTopic, numberOfPartitions: 1, replicationFactor: 1)
            .AddConsumer(consumer =>
                consumer
                    .WithName(kafka.ConsumerName)
                    .Topic(kafka.RawTopic)
                    .WithGroupId(kafka.ConsumerGroup)
                    .WithWorkersCount(kafka.WorkersCount)
                    .WithBufferSize(kafka.BufferSize)
                    .WithAutoOffsetReset(KafkaFlow.AutoOffsetReset.Earliest)
                    .WithConsumerConfig(new ConsumerConfig { ClientId = kafka.ClientId })
                    .AddMiddlewares(middlewares =>
                        middlewares
                            .Add<RawMessageDeadLetterMiddleware>(MiddlewareLifetime.Message)
                            .AddSingleTypeDeserializer<WeakAppMetersPolledMessage, JsonCoreDeserializer>()
                            .AddTypedHandlers(handlers =>
                                handlers
                                    .WithHandlerLifetime(InstanceLifetime.Scoped)
                                    .AddHandler<WeakAppMetersMessageHandler>()
                                    .WhenNoHandlerFound(_ =>
                                        throw new JsonException("Raw Kafka message has no registered handler")
                                    )
                            )
                    )
            )
            .AddProducer(KafkaProcessingEventPublisher.ProcessedProducerName, producer =>
                producer
                    .DefaultTopic(kafka.ProcessedTopic)
                    .WithAcks(KafkaFlow.Acks.All)
                    .WithProducerConfig(
                        new ProducerConfig
                        {
                            ClientId = kafka.ClientId,
                            MessageTimeoutMs = kafka.ProducerTimeoutMs,
                            SocketTimeoutMs = kafka.ProducerTimeoutMs,
                            RequestTimeoutMs = Math.Min(kafka.ProducerTimeoutMs, 5_000),
                        }
                    )
                    .AddMiddlewares(middlewares => middlewares.AddSerializer<JsonCoreSerializer>())
            )
            .AddProducer(KafkaProcessingEventPublisher.RawDeadLetterProducerName, producer =>
                producer
                    .DefaultTopic(kafka.RawDeadLetterTopic)
                    .WithAcks(KafkaFlow.Acks.All)
                    .WithProducerConfig(
                        new ProducerConfig
                        {
                            ClientId = kafka.ClientId,
                            MessageTimeoutMs = kafka.ProducerTimeoutMs,
                            SocketTimeoutMs = kafka.ProducerTimeoutMs,
                            RequestTimeoutMs = Math.Min(kafka.ProducerTimeoutMs, 5_000),
                        }
                    )
                    .AddMiddlewares(middlewares => middlewares.AddSerializer<JsonCoreSerializer>())
            )
    )
);

builder.Services.AddHostedService<ProcessedReadingsOutboxWorker>();

IHost host = builder.Build();

await host.MigrateProcessorDatabaseAsync();
await host.RunAsync();

static string[] ParseBrokers(string? value) =>
    string.IsNullOrWhiteSpace(value)
        ? []
        : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

static bool IsValidTopic(string? value) =>
    !string.IsNullOrWhiteSpace(value)
    && value.Length <= 249
    && value is not "." and not ".."
    && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_');
