namespace WeakAppWrapper.Ingestor.Configuration;

public class WeakAppConfiguration
{
    internal const int DefaultMaxResponseBytes = 512 * 1024;
    internal const int MaximumMaxResponseBytes = 768 * 1024;

    public const string SectionName = "WeakApp";

    public required string BaseUrl { get; init; }
    public required string ApiKey { get; init; }
    public required int TimeoutSeconds { get; init; }
    public int MaxResponseBytes { get; init; } = DefaultMaxResponseBytes;
    public required WeakAppRetryConfiguration Retry { get; init; }
}

public class WeakAppRetryConfiguration
{
    public const int DefaultMaxDelaySeconds = 30;

    public required int MaxRetries { get; init; }
    public required int DelaySeconds { get; init; }
    public int MaxDelaySeconds { get; init; } = DefaultMaxDelaySeconds;
}
