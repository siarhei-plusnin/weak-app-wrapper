using Microsoft.EntityFrameworkCore;
using WeakAppWrapper.Persistence.Infrastructure.Persistence;
using WeakAppWrapper.WebApi.Api;
using WeakAppWrapper.WebApi.Mappings;
using WeakAppWrapper.WebApi.Models;
using WeakAppWrapper.WebApi.Projections;
using WeakAppWrapper.WebApi.Specifications;

namespace WeakAppWrapper.WebApi.Api.Endpoints;

public static class AggregationEndpoints
{
    public static RouteGroupBuilder MapAggregationEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet(
                "/aggregations/by-location",
                async (
                    [AsParameters] LocationAggregationQueryParameters parameters,
                    ApplicationDbContext db,
                    TimeProvider timeProvider,
                    CancellationToken cancellationToken
                ) =>
                {
                    ReadingFilter filter = parameters
                        .ToReadingFilter()
                        .WithDefaultWindow(timeProvider.GetUtcNow(), ReadingQueryDefaults.DefaultAggregationWindow);

                    List<AggregationQueryRow> rows = await db.Apply(
                            new ReadingAggregationSpecification(
                                filter,
                                ReadingAggregationDimension.Location,
                                TimeBucket.Hour,
                                parameters.ToAggregationLimit()
                            )
                        )
                        .ToListAsync(cancellationToken);

                    return Results.Ok(rows.Select(row => row.ToAggregationResponse()).ToArray());
                }
            )
            .ValidateWithFluentValidation<LocationAggregationQueryParameters>()
            .WithName("GetAggregationsByLocation")
            .WithSummary("Aggregate readings by source and location name.")
            .Produces<IReadOnlyList<AggregationResponse>>()
            .ProducesValidationProblem();

        api.MapGet(
                "/aggregations/by-type",
                async (
                    [AsParameters] TypeAggregationQueryParameters parameters,
                    ApplicationDbContext db,
                    TimeProvider timeProvider,
                    CancellationToken cancellationToken
                ) =>
                {
                    ReadingFilter filter = parameters
                        .ToReadingFilter()
                        .WithDefaultWindow(timeProvider.GetUtcNow(), ReadingQueryDefaults.DefaultAggregationWindow);

                    List<AggregationQueryRow> rows = await db.Apply(
                            new ReadingAggregationSpecification(
                                filter,
                                ReadingAggregationDimension.Type,
                                TimeBucket.Hour,
                                parameters.ToAggregationLimit()
                            )
                        )
                        .ToListAsync(cancellationToken);

                    return Results.Ok(rows.Select(row => row.ToAggregationResponse()).ToArray());
                }
            )
            .ValidateWithFluentValidation<TypeAggregationQueryParameters>()
            .WithName("GetAggregationsByType")
            .WithSummary("Aggregate readings by source and meter type.")
            .Produces<IReadOnlyList<AggregationResponse>>()
            .ProducesValidationProblem();

        api.MapGet(
                "/aggregations/by-time",
                async (
                    [AsParameters] TimeAggregationQueryParameters parameters,
                    ApplicationDbContext db,
                    TimeProvider timeProvider,
                    CancellationToken cancellationToken
                ) =>
                {
                    ReadingFilter filter = parameters
                        .ToReadingFilter()
                        .WithDefaultWindow(timeProvider.GetUtcNow(), ReadingQueryDefaults.DefaultAggregationWindow);

                    List<AggregationQueryRow> rows = await db.Apply(
                            new ReadingAggregationSpecification(
                                filter,
                                ReadingAggregationDimension.Time,
                                parameters.ToTimeBucket(),
                                parameters.ToAggregationLimit()
                            )
                        )
                        .ToListAsync(cancellationToken);

                    return Results.Ok(rows.Select(row => row.ToAggregationResponse()).ToArray());
                }
            )
            .ValidateWithFluentValidation<TimeAggregationQueryParameters>()
            .WithName("GetAggregationsByTime")
            .WithSummary("Aggregate readings into bounded minute, hour, or day buckets.")
            .Produces<IReadOnlyList<AggregationResponse>>()
            .ProducesValidationProblem();

        return api;
    }
}
