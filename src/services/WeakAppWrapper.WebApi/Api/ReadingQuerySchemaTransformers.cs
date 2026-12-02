using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using WeakAppWrapper.WebApi.Models;

namespace WeakAppWrapper.WebApi.Api;

public sealed class ReadingQuerySchemaTransformer : IOpenApiSchemaTransformer
{
    public Task TransformAsync(
        OpenApiSchema schema,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken
    )
    {
        IReadOnlyList<string>? acceptedValues = context.ParameterDescription?.Name switch
        {
            "metricKey" => MetricCatalog.AcceptedValues,
            "sortBy" => ReadingQueryParser.AcceptedSortFields,
            "sortDirection" => ReadingQueryParser.AcceptedSortDirections,
            "bucket" => ReadingQueryParser.AcceptedTimeBuckets,
            _ => null,
        };

        if (acceptedValues is not null)
        {
            schema.Type = JsonSchemaType.String;
            schema.Properties = null;
            schema.Required = null;
            schema.Enum = acceptedValues.Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
        }

        return Task.CompletedTask;
    }
}
