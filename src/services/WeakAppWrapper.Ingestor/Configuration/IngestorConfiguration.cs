namespace WeakAppWrapper.Ingestor.Configuration;

public class IngestorConfiguration
{
    public const string SectionName = "Ingestor";
    public const int DefaultPublicationRetryDelayMilliseconds = 250;
    public const int DefaultPublicationMaxDelayMilliseconds = 5000;

    public required int PollIntervalSeconds { get; init; }
    public int PublicationRetryDelayMilliseconds { get; init; } = DefaultPublicationRetryDelayMilliseconds;
    public int PublicationMaxDelayMilliseconds { get; init; } = DefaultPublicationMaxDelayMilliseconds;
}
