using Microsoft.AspNetCore.Mvc;

namespace WeakAppWrapper.WebApi.Api;

public abstract class ReadingFilterQueryParameters
{
    [FromQuery(Name = "source")]
    public string? Source { get; set; }

    [FromQuery(Name = "name")]
    public string? Name { get; set; }

    [FromQuery(Name = "type")]
    public string? Type { get; set; }

    [FromQuery(Name = "metricKey")]
    public string? MetricKey { get; set; }

    [FromQuery(Name = "from")]
    public DateTimeOffset? From { get; set; }

    [FromQuery(Name = "to")]
    public DateTimeOffset? To { get; set; }

    [FromQuery(Name = "minValue")]
    public double? MinValue { get; set; }

    [FromQuery(Name = "maxValue")]
    public double? MaxValue { get; set; }
}

public sealed class ReadingQueryParameters : ReadingFilterQueryParameters
{
    [FromQuery(Name = "page")]
    public int? Page { get; set; }

    [FromQuery(Name = "pageSize")]
    public int? PageSize { get; set; }

    [FromQuery(Name = "sortBy")]
    public string? SortBy { get; set; }

    [FromQuery(Name = "sortDirection")]
    public string? SortDirection { get; set; }
}

public sealed class LatestReadingQueryParameters : ReadingFilterQueryParameters
{
    [FromQuery(Name = "limit")]
    public int? Limit { get; set; }
}

public abstract class AggregationQueryParameters : ReadingFilterQueryParameters
{
    [FromQuery(Name = "limit")]
    public int? Limit { get; set; }
}

public sealed class LocationAggregationQueryParameters : AggregationQueryParameters;

public sealed class TypeAggregationQueryParameters : AggregationQueryParameters;

public sealed class TimeAggregationQueryParameters : AggregationQueryParameters
{
    [FromQuery(Name = "bucket")]
    public string? Bucket { get; set; }
}
