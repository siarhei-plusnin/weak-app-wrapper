using System.Text;
using System.Text.Json;
using WeakAppWrapper.Contracts.Messages;

namespace WeakAppWrapper.Processor.Application;

public static class WeakAppReadingNormalizer
{
    private const string DefaultSource = "weakapp";
    private const int MaxSourceLength = 100;
    private const int MaxSourceMessageIdLength = 200;
    private const int MaxTypeLength = 100;
    private const int MaxNameLength = 200;
    private const int MaxMeterCount = 10_000;
    private const int MaxPayloadBytes = 768 * 1024;

    public static IReadOnlyList<NormalizedReading> Normalize(WeakAppMetersPolledMessage message)
    {
        string messageId = ReadRequiredString(
            message.MessageId,
            "WeakApp poll messageId must be a non-empty string",
            MaxSourceMessageIdLength
        );

        if (message.FetchedAt == default)
        {
            throw new WeakAppPayloadException("WeakApp poll is missing a valid fetchedAt timestamp");
        }

        string source = string.IsNullOrWhiteSpace(message.Source) ? DefaultSource : message.Source.Trim();
        if (source.Length > MaxSourceLength)
        {
            throw new WeakAppPayloadException("WeakApp source exceeds the maximum supported length");
        }

        if (message.Payload.ValueKind != JsonValueKind.Array)
        {
            throw new WeakAppPayloadException("WeakApp payload root must be a JSON array of meters");
        }

        if (message.Payload.GetArrayLength() > MaxMeterCount)
        {
            throw new WeakAppPayloadException($"WeakApp payload exceeds the maximum of {MaxMeterCount} meters");
        }

        if (Encoding.UTF8.GetByteCount(message.Payload.GetRawText()) > MaxPayloadBytes)
        {
            throw new WeakAppPayloadException($"WeakApp payload exceeds the maximum of {MaxPayloadBytes} bytes");
        }

        return message
            .Payload.EnumerateArray()
            .Select(
                (meter, itemIndex) =>
                {
                    if (meter.ValueKind != JsonValueKind.Object)
                    {
                        throw new WeakAppPayloadException("WeakApp meter entries must be JSON objects");
                    }

                    string type = ReadRequiredString(
                        meter,
                        "type",
                        "WeakApp meter type must be a non-empty string",
                        MaxTypeLength
                    );
                    string name = ReadRequiredName(meter);
                    JsonElement payload = ReadPayloadObject(meter);
                    ValidateKnownPayload(type, payload);

                    return new NormalizedReading(
                        source,
                        messageId,
                        itemIndex,
                        type,
                        name,
                        payload.Clone(),
                        meter.Clone(),
                        message.FetchedAt
                    );
                }
            )
            .ToArray();
    }

    private static JsonElement ReadPayloadObject(JsonElement meter)
    {
        if (!meter.TryGetProperty("payload", out JsonElement payload) || payload.ValueKind != JsonValueKind.Object)
        {
            throw new WeakAppPayloadException("WeakApp meter payload must be a JSON object");
        }

        return payload;
    }

    private static string ReadRequiredName(JsonElement meter)
    {
        if (!meter.TryGetProperty("name", out JsonElement property) || property.ValueKind != JsonValueKind.String)
        {
            throw new WeakAppPayloadException("WeakApp meter name must be a non-empty string");
        }

        string name = property.GetString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new WeakAppPayloadException("WeakApp meter name must be a non-empty string");
        }

        if (name.Length > MaxNameLength)
        {
            throw new WeakAppPayloadException(
                $"WeakApp meter name exceeds the maximum supported length of {MaxNameLength}"
            );
        }

        return name;
    }

    private static void ValidateKnownPayload(string type, JsonElement payload)
    {
        switch (type)
        {
            case "air_quality":
                RequireNumber(payload, "co2", type);
                RequireNumber(payload, "pm25", type);
                RequireNumber(payload, "humidity", type);
                break;
            case "energy":
                RequireNumber(payload, "energy", type);
                break;
            case "motion":
                if (
                    !payload.TryGetProperty("motionDetected", out JsonElement motion)
                    || motion.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                )
                {
                    throw new WeakAppPayloadException(
                        "WeakApp motion payload must contain a boolean motionDetected value"
                    );
                }

                break;
        }
    }

    private static void RequireNumber(JsonElement payload, string propertyName, string type)
    {
        if (
            !payload.TryGetProperty(propertyName, out JsonElement value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetDouble(out _)
        )
        {
            throw new WeakAppPayloadException($"WeakApp {type} payload must contain a numeric {propertyName} value");
        }
    }

    private static string ReadRequiredString(
        JsonElement element,
        string propertyName,
        string errorMessage,
        int maxLength
    )
    {
        if (
            !element.TryGetProperty(propertyName, out JsonElement property)
            || property.ValueKind != JsonValueKind.String
        )
        {
            throw new WeakAppPayloadException(errorMessage);
        }

        return ReadRequiredString(property.GetString(), errorMessage, maxLength);
    }

    private static string ReadRequiredString(string? value, string errorMessage, int maxLength)
    {
        string normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length == 0)
        {
            throw new WeakAppPayloadException(errorMessage);
        }

        if (normalized.Length > maxLength)
        {
            throw new WeakAppPayloadException($"WeakApp value exceeds the maximum supported length of {maxLength}");
        }

        return normalized;
    }
}
