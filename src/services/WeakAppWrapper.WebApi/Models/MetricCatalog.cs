namespace WeakAppWrapper.WebApi.Models;

public sealed record MetricDefinition(
    MetricKey Key,
    string JsonKey,
    string ReadingType,
    MetricValueKind ValueKind,
    string JsonType,
    string ApiName
);

public static class MetricCatalog
{
    public static IReadOnlyList<MetricDefinition> Definitions { get; } =
    [
        new(MetricKey.Co2, "co2", "air_quality", MetricValueKind.Numeric, "number", "co2"),
        new(MetricKey.Pm25, "pm25", "air_quality", MetricValueKind.Numeric, "number", "pm25"),
        new(MetricKey.Humidity, "humidity", "air_quality", MetricValueKind.Numeric, "number", "humidity"),
        new(MetricKey.Energy, "energy", "energy", MetricValueKind.Numeric, "number", "energy"),
        new(MetricKey.MotionDetected, "motionDetected", "motion", MetricValueKind.Boolean, "boolean", "motionDetected"),
    ];

    public static IReadOnlyList<string> AcceptedValues { get; } =
    [.. Definitions.Select(definition => definition.ApiName)];

    public static MetricDefinition GetDefinition(MetricKey metricKey) =>
        TryGetDefinition(metricKey, out MetricDefinition definition)
            ? definition
            : throw new ArgumentOutOfRangeException(nameof(metricKey), metricKey, "Unknown metric key.");

    public static bool TryGetDefinition(MetricKey metricKey, out MetricDefinition definition)
    {
        MetricDefinition? match = Definitions.FirstOrDefault(definition => definition.Key == metricKey);

        if (match is not null)
        {
            definition = match;
            return true;
        }

        definition = null!;
        return false;
    }

    public static bool TryParse(string? value, out MetricKey metricKey)
    {
        string? normalized = value?.Trim();
        MetricDefinition? definition = Definitions.FirstOrDefault(definition =>
            string.Equals(definition.ApiName, normalized, StringComparison.OrdinalIgnoreCase)
        );

        if (definition is not null)
        {
            metricKey = definition.Key;
            return true;
        }

        if (string.Equals(normalized, "motion_detected", StringComparison.OrdinalIgnoreCase))
        {
            metricKey = MetricKey.MotionDetected;
            return true;
        }

        metricKey = default;
        return false;
    }
}
