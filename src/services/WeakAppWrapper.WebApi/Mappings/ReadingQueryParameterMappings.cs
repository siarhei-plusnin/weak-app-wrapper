using WeakAppWrapper.WebApi.Api;
using WeakAppWrapper.WebApi.Models;

namespace WeakAppWrapper.WebApi.Mappings;

public static class ReadingQueryParameterMappings
{
    public static ReadingFilter ToReadingFilter(this ReadingFilterQueryParameters parameters)
    {
        MetricKey? metricKey = MetricCatalog.TryParse(parameters.MetricKey, out MetricKey parsedMetricKey)
            ? parsedMetricKey
            : null;

        return new(
            parameters.Source,
            parameters.Name,
            parameters.Type,
            metricKey,
            parameters.From,
            parameters.To,
            parameters.MinValue,
            parameters.MaxValue
        );
    }

    public static ReadingQueryRequest ToReadingQueryRequest(this ReadingQueryParameters parameters)
    {
        _ = ReadingQueryParser.TryParseSortField(parameters.SortBy, out ReadingSortField sortBy);
        _ = ReadingQueryParser.TryParseSortDirection(parameters.SortDirection, out ReadingSortDirection sortDirection);

        return new(
            parameters.ToReadingFilter(),
            parameters.Page ?? 1,
            parameters.PageSize ?? ReadingQueryRequest.DefaultPageSize,
            sortBy,
            sortDirection
        );
    }

    public static LatestReadingsRequest ToLatestReadingsRequest(this LatestReadingQueryParameters parameters) =>
        new(parameters.ToReadingFilter(), parameters.Limit ?? ReadingQueryRequest.DefaultLatestLimit);

    public static AggregationRequest ToAggregationRequest(this AggregationQueryParameters parameters) =>
        new(parameters.ToReadingFilter(), parameters.Limit ?? ReadingQueryRequest.DefaultAggregationLimit);

    public static int ToLatestLimit(this LatestReadingQueryParameters parameters) =>
        parameters.Limit ?? ReadingQueryRequest.DefaultLatestLimit;

    public static int ToAggregationLimit(this AggregationQueryParameters parameters) =>
        parameters.Limit ?? ReadingQueryRequest.DefaultAggregationLimit;

    public static TimeBucket ToTimeBucket(this TimeAggregationQueryParameters parameters)
    {
        _ = ReadingQueryParser.TryParseTimeBucket(parameters.Bucket, out TimeBucket bucket);
        return bucket;
    }
}
