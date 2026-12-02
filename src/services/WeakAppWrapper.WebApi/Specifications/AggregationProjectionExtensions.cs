using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using WeakAppWrapper.Persistence.Infrastructure.Persistence;
using WeakAppWrapper.WebApi.Models;
using WeakAppWrapper.WebApi.Projections;

namespace WeakAppWrapper.WebApi.Specifications;

public static class AggregationProjectionExtensions
{
    extension(ApplicationDbContext db)
    {
        public IQueryable<AggregationQueryRow> Apply(ReadingAggregationSpecification specification)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(specification.Limit);

            ReadingFilter filter = specification.Filter;
            MetricDefinition? metric = filter.MetricKey is MetricKey metricKey
                ? MetricCatalog.GetDefinition(metricKey)
                : null;
            (string selectedDimension, string groupBy, string orderBy) = GetDimensionSql(specification);
            string sql = $"""
                WITH filtered AS (
                    SELECT
                        source,
                        name,
                        type,
                        captured_at,
                        CASE
                            WHEN @metricJsonType = 'number'
                                AND jsonb_typeof(raw_record -> 'payload' -> @metricKey) = 'number'
                                AND pg_input_is_valid(raw_record -> 'payload' ->> @metricKey, 'double precision')
                            THEN (raw_record -> 'payload' ->> @metricKey)::double precision
                            ELSE NULL::double precision
                        END AS "MetricValue",
                        CASE
                            WHEN @metricJsonType = 'boolean'
                                AND jsonb_typeof(raw_record -> 'payload' -> @metricKey) = 'boolean'
                            THEN (raw_record -> 'payload' ->> @metricKey)::boolean
                            ELSE NULL::boolean
                        END AS "MetricBoolean"
                    FROM readings
                    WHERE (@source IS NULL OR source = @source)
                        AND (@name IS NULL OR name = @name)
                        AND (@type IS NULL OR type = @type)
                        AND (@from IS NULL OR captured_at >= @from)
                        AND (@to IS NULL OR captured_at <= @to)
                        AND (
                            @metricKey IS NULL
                            OR (
                                type = @metricType
                                AND jsonb_typeof(raw_record -> 'payload' -> @metricKey) = @metricJsonType
                                AND (
                                    @metricJsonType <> 'number'
                                    OR pg_input_is_valid(raw_record -> 'payload' ->> @metricKey, 'double precision')
                                )
                            )
                        )
                        AND (
                            @minimum IS NULL
                            OR CASE
                                WHEN jsonb_typeof(raw_record -> 'payload' -> @metricKey) = 'number'
                                    AND pg_input_is_valid(raw_record -> 'payload' ->> @metricKey, 'double precision')
                                THEN (raw_record -> 'payload' ->> @metricKey)::double precision
                                ELSE NULL
                            END >= @minimum
                        )
                        AND (
                            @maximum IS NULL
                            OR CASE
                                WHEN jsonb_typeof(raw_record -> 'payload' -> @metricKey) = 'number'
                                    AND pg_input_is_valid(raw_record -> 'payload' ->> @metricKey, 'double precision')
                                THEN (raw_record -> 'payload' ->> @metricKey)::double precision
                                ELSE NULL
                            END <= @maximum
                        )
                ), aggregated AS (
                    SELECT
                        source AS "Source",
                        {selectedDimension},
                        COUNT(*)::bigint AS "Count",
                        SUM("MetricValue") AS "Sum",
                        AVG("MetricValue") AS "Average",
                        MIN("MetricValue") AS "Minimum",
                        MAX("MetricValue") AS "Maximum",
                        COUNT(*) FILTER (WHERE "MetricBoolean" IS TRUE)::bigint AS "TrueCount",
                        COUNT(*) FILTER (WHERE "MetricBoolean" IS FALSE)::bigint AS "FalseCount"
                    FROM filtered
                    GROUP BY {groupBy}
                )
                SELECT
                    "Source",
                    "Name",
                    "Type",
                    "BucketStart",
                    @metricApiName AS "MetricKey",
                    "Count",
                    "Sum",
                    "Average",
                    "Minimum",
                    "Maximum",
                    CASE WHEN @metricJsonType = 'boolean' THEN "TrueCount" ELSE NULL::bigint END AS "TrueCount",
                    CASE WHEN @metricJsonType = 'boolean' THEN "FalseCount" ELSE NULL::bigint END AS "FalseCount",
                    CASE
                        WHEN @metricJsonType = 'boolean' AND "Count" > 0
                        THEN "TrueCount"::double precision / "Count"::double precision
                        ELSE NULL::double precision
                    END AS "TrueRate"
                FROM aggregated
                ORDER BY {orderBy}
                LIMIT @limit
                """;

            return db.Database.SqlQueryRaw<AggregationQueryRow>(
                sql,
                [
                    CreateParameter("source", NpgsqlDbType.Text, filter.Source),
                    CreateParameter("name", NpgsqlDbType.Text, filter.Name),
                    CreateParameter("type", NpgsqlDbType.Text, filter.Type),
                    CreateParameter("from", NpgsqlDbType.TimestampTz, filter.From),
                    CreateParameter("to", NpgsqlDbType.TimestampTz, filter.To),
                    CreateParameter("metricKey", NpgsqlDbType.Text, metric?.JsonKey),
                    CreateParameter("metricType", NpgsqlDbType.Text, metric?.ReadingType),
                    CreateParameter("metricJsonType", NpgsqlDbType.Text, metric?.JsonType),
                    CreateParameter("metricApiName", NpgsqlDbType.Text, metric?.ApiName),
                    CreateParameter("minimum", NpgsqlDbType.Double, filter.MinValue),
                    CreateParameter("maximum", NpgsqlDbType.Double, filter.MaxValue),
                    CreateParameter("limit", NpgsqlDbType.Integer, specification.Limit),
                ]
            );
        }
    }

    private static (string Select, string GroupBy, string OrderBy) GetDimensionSql(
        ReadingAggregationSpecification specification
    )
    {
        if (specification.Dimension == ReadingAggregationDimension.Time)
        {
            string bucket = specification.Bucket switch
            {
                TimeBucket.Minute => "minute",
                TimeBucket.Hour => "hour",
                TimeBucket.Day => "day",
                _ => throw new ArgumentOutOfRangeException(nameof(specification), "Unsupported time bucket."),
            };
            string expression = $"date_trunc('{bucket}', captured_at AT TIME ZONE 'UTC') AT TIME ZONE 'UTC'";
            return (
                $"NULL::text AS \"Name\", NULL::text AS \"Type\", {expression} AS \"BucketStart\"",
                $"source, {expression}",
                "\"Source\", \"BucketStart\" DESC"
            );
        }

        return specification.Dimension switch
        {
            ReadingAggregationDimension.Location => (
                "name AS \"Name\", NULL::text AS \"Type\", NULL::timestamptz AS \"BucketStart\"",
                "source, name",
                "\"Source\", \"Name\""
            ),
            ReadingAggregationDimension.Type => (
                "NULL::text AS \"Name\", type AS \"Type\", NULL::timestamptz AS \"BucketStart\"",
                "source, type",
                "\"Source\", \"Type\""
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(specification), "Unsupported aggregation dimension."),
        };
    }

    private static NpgsqlParameter CreateParameter(string name, NpgsqlDbType type, object? value) =>
        new(name, type) { Value = value ?? DBNull.Value };
}
