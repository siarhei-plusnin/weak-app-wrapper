using KafkaFlow;
using KafkaFlow.Serializer;
using WeakAppWrapper.Ingestor;
using WeakAppWrapper.Ingestor.Application;
using WeakAppWrapper.Ingestor.Configuration;
using WeakAppWrapper.Ingestor.Infrastructure;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder
    .Services.AddOptions<IngestorConfiguration>()
    .Bind(builder.Configuration.GetSection(IngestorConfiguration.SectionName))
    .Validate(
        configuration => configuration.PollIntervalSeconds is > 0 and <= 4_294_967,
        "Ingestor:PollIntervalSeconds must be between 1 and 4294967"
    )
    .Validate(
        configuration => configuration.PublicationRetryDelayMilliseconds > 0,
        "Ingestor:PublicationRetryDelayMilliseconds must be greater than zero"
    )
    .Validate(
        configuration => configuration.PublicationMaxDelayMilliseconds > 0,
        "Ingestor:PublicationMaxDelayMilliseconds must be greater than zero"
    )
    .Validate(
        configuration =>
            configuration.PublicationMaxDelayMilliseconds >= configuration.PublicationRetryDelayMilliseconds,
        "Ingestor:PublicationMaxDelayMilliseconds must be greater than or equal to PublicationRetryDelayMilliseconds"
    )
    .ValidateOnStart();

builder
    .Services.AddOptions<WeakAppConfiguration>()
    .Bind(builder.Configuration.GetSection(WeakAppConfiguration.SectionName))
    .Validate(
        configuration =>
            Uri.TryCreate(configuration.BaseUrl, UriKind.Absolute, out Uri? baseUri)
            && (baseUri.Scheme == Uri.UriSchemeHttp || baseUri.Scheme == Uri.UriSchemeHttps),
        "WeakApp:BaseUrl must be an absolute HTTP or HTTPS URI"
    )
    .Validate(configuration => !string.IsNullOrWhiteSpace(configuration.ApiKey), "WeakApp:ApiKey must be provided")
    .Validate(configuration => configuration.TimeoutSeconds > 0, "WeakApp:TimeoutSeconds must be greater than zero")
    .Validate(configuration => configuration.Retry is not null, "WeakApp:Retry must be provided")
    .Validate(
        configuration => configuration.Retry is not null && configuration.Retry.MaxRetries >= 0,
        "WeakApp:Retry:MaxRetries must be zero or greater"
    )
    .Validate(
        configuration => configuration.Retry is not null && configuration.Retry.DelaySeconds > 0,
        "WeakApp:Retry:DelaySeconds must be greater than zero"
    )
    .Validate(
        configuration =>
            configuration.Retry is not null
            && configuration.Retry.MaxDelaySeconds > 0
            && configuration.Retry.MaxDelaySeconds >= configuration.Retry.DelaySeconds,
        "WeakApp:Retry:MaxDelaySeconds must be positive and greater than or equal to DelaySeconds"
    )
    .Validate(
        configuration => configuration.MaxResponseBytes is > 0 and <= WeakAppConfiguration.MaximumMaxResponseBytes,
        $"WeakApp:MaxResponseBytes must be between 1 and {WeakAppConfiguration.MaximumMaxResponseBytes}"
    )
    .ValidateOnStart();

builder
    .Services.AddOptions<KafkaConfiguration>()
    .Bind(builder.Configuration.GetSection(KafkaConfiguration.SectionName))
    .Validate(
        configuration => !string.IsNullOrWhiteSpace(configuration.BootstrapServers),
        "Kafka:BootstrapServers must be provided"
    )
    .Validate(configuration => !string.IsNullOrWhiteSpace(configuration.Topic), "Kafka:Topic must be provided")
    .Validate(configuration => !string.IsNullOrWhiteSpace(configuration.ClientId), "Kafka:ClientId must be provided")
    .Validate(
        configuration => configuration.ProducerDeliveryTimeoutMilliseconds is > 0 and <= 30_000,
        "Kafka:ProducerDeliveryTimeoutMilliseconds must be between 1 and 30000"
    )
    .ValidateOnStart();

KafkaConfiguration kafka = builder
    .Configuration.GetRequiredSection(KafkaConfiguration.SectionName)
    .Get<KafkaConfiguration>()
    ?? throw new InvalidOperationException("Kafka configuration section is required");

builder.Services.AddKafkaFlowHostedService(kafkaFlow =>
    kafkaFlow.AddCluster(cluster =>
        cluster
            .WithBrokers(kafka.GetBrokers())
            .CreateTopicIfNotExists(kafka.Topic, numberOfPartitions: 1, replicationFactor: 1)
            .AddProducer(WeakAppMetersIngestionWorker.KafkaProducerName, producer =>
                producer
                    .DefaultTopic(kafka.Topic)
                    .WithAcks(KafkaFlow.Acks.All)
                    .WithProducerConfig(kafka.CreateProducerConfig())
                    .AddMiddlewares(middlewares => middlewares.AddSerializer<JsonCoreSerializer>())
            )
    )
);

builder.Services.AddWeakAppHttpClient();
builder.Services.AddSingleton<IWeakAppMetersClient, WeakAppMetersClient>();
builder.Services.AddHostedService<WeakAppMetersIngestionWorker>();

IHost host = builder.Build();

host.Run();
