using HotChocolate.Types;
using WeakAppWrapper.WebApi.Models;

namespace WeakAppWrapper.WebApi.GraphQL.Models;

[GraphQLName("ReadingAggregation")]
public sealed record ReadingAggregationGraph(
    string Source,
    string? Name,
    string? Type,
    DateTimeOffset? BucketStart,
    MetricKey? MetricKey,
    long Count,
    double? Sum,
    double? Average,
    double? Minimum,
    double? Maximum,
    long? TrueCount,
    long? FalseCount,
    double? TrueRate
)
{
    public string? LocationName => Name;
}
