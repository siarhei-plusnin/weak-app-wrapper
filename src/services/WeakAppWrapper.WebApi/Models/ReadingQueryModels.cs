namespace WeakAppWrapper.WebApi.Models;

public enum ReadingSortField
{
    CapturedAt,
    Name,
    Type,
    Source,
}

public enum ReadingSortDirection
{
    Ascending,
    Descending,
}

public enum TimeBucket
{
    Minute,
    Hour,
    Day,
}

public sealed record ReadingFilter(
    string? Source,
    string? Name,
    string? Type,
    MetricKey? MetricKey,
    DateTimeOffset? From,
    DateTimeOffset? To,
    double? MinValue,
    double? MaxValue
)
{
    public static ReadingFilter Empty { get; } = new(null, null, null, null, null, null, null, null);

    public ReadingFilter WithDefaultWindow(DateTimeOffset now, TimeSpan window)
    {
        if (From is not null || To is not null)
        {
            return this;
        }

        return this with
        {
            From = now - window,
            To = now,
        };
    }
}

public sealed record ReadingQueryRequest(
    ReadingFilter Filter,
    int Page,
    int PageSize,
    ReadingSortField SortBy,
    ReadingSortDirection SortDirection
)
{
    public const int DefaultPageSize = 50;
    public const int MaximumPageSize = 100;
    public const int MaximumPageOffset = 1_000_000;
    public const int DefaultLatestLimit = 100;
    public const int MaximumLatestLimit = 500;
    public const int DefaultAggregationLimit = 500;
    public const int MaximumAggregationLimit = 1_000;
}

public sealed record LatestReadingsRequest(ReadingFilter Filter, int Limit);

public sealed record AggregationRequest(ReadingFilter Filter, int Limit);

public static class ReadingQueryDefaults
{
    public static readonly TimeSpan DefaultAggregationWindow = TimeSpan.FromDays(30);
}
