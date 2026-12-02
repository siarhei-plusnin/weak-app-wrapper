using FluentValidation;
using HotChocolate.CostAnalysis.Types;
using Microsoft.EntityFrameworkCore;
using WeakAppWrapper.Persistence.Infrastructure.Persistence;
using WeakAppWrapper.WebApi.GraphQL.Mappers;
using WeakAppWrapper.WebApi.GraphQL.Models;
using WeakAppWrapper.WebApi.Mappings;
using WeakAppWrapper.WebApi.Models;
using WeakAppWrapper.WebApi.Projections;
using WeakAppWrapper.WebApi.Specifications;

namespace WeakAppWrapper.WebApi.GraphQL;

[ExtendObjectType(typeof(ReadingQuery))]
public sealed class AggregationQuery(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IValidator<AggregationRequest> aggregationRequestValidator,
    TimeProvider timeProvider
)
{
    [Cost(20)]
    public async Task<IReadOnlyList<ReadingAggregationGraph>> GetAggregationsByLocationAsync(
        ReadingFilterInput? filter,
        int limit = ReadingQueryRequest.DefaultAggregationLimit,
        CancellationToken cancellationToken = default
    )
    {
        ReadingFilter readingFilter = ApplyDefaultWindow(filter?.ToReadingFilter() ?? ReadingFilter.Empty);
        GraphQLValidation.ThrowIfInvalid(await ValidateAsync(readingFilter, limit, cancellationToken));

        await using ApplicationDbContext db = await contextFactory.CreateDbContextAsync(cancellationToken);
        List<AggregationQueryRow> rows = await db.Apply(
                new ReadingAggregationSpecification(
                    readingFilter,
                    ReadingAggregationDimension.Location,
                    TimeBucket.Hour,
                    limit
                )
            )
            .ToListAsync(cancellationToken);

        return rows.Select(row => row.ToGraphAggregation()).ToArray();
    }

    [Cost(20)]
    public async Task<IReadOnlyList<ReadingAggregationGraph>> GetAggregationsByTypeAsync(
        ReadingFilterInput? filter,
        int limit = ReadingQueryRequest.DefaultAggregationLimit,
        CancellationToken cancellationToken = default
    )
    {
        ReadingFilter readingFilter = ApplyDefaultWindow(filter?.ToReadingFilter() ?? ReadingFilter.Empty);
        GraphQLValidation.ThrowIfInvalid(await ValidateAsync(readingFilter, limit, cancellationToken));

        await using ApplicationDbContext db = await contextFactory.CreateDbContextAsync(cancellationToken);
        List<AggregationQueryRow> rows = await db.Apply(
                new ReadingAggregationSpecification(
                    readingFilter,
                    ReadingAggregationDimension.Type,
                    TimeBucket.Hour,
                    limit
                )
            )
            .ToListAsync(cancellationToken);

        return rows.Select(row => row.ToGraphAggregation()).ToArray();
    }

    [Cost(20)]
    public async Task<IReadOnlyList<ReadingAggregationGraph>> GetAggregationsByTimeAsync(
        ReadingFilterInput? filter,
        TimeBucket bucket = TimeBucket.Hour,
        int limit = ReadingQueryRequest.DefaultAggregationLimit,
        CancellationToken cancellationToken = default
    )
    {
        ReadingFilter readingFilter = ApplyDefaultWindow(filter?.ToReadingFilter() ?? ReadingFilter.Empty);
        GraphQLValidation.ThrowIfInvalid(await ValidateAsync(readingFilter, limit, cancellationToken));

        await using ApplicationDbContext db = await contextFactory.CreateDbContextAsync(cancellationToken);
        List<AggregationQueryRow> rows = await db.Apply(
                new ReadingAggregationSpecification(readingFilter, ReadingAggregationDimension.Time, bucket, limit)
            )
            .ToListAsync(cancellationToken);

        return rows.Select(row => row.ToGraphAggregation()).ToArray();
    }

    private ReadingFilter ApplyDefaultWindow(ReadingFilter filter) =>
        filter.WithDefaultWindow(timeProvider.GetUtcNow(), ReadingQueryDefaults.DefaultAggregationWindow);

    private Task<FluentValidation.Results.ValidationResult> ValidateAsync(
        ReadingFilter filter,
        int limit,
        CancellationToken cancellationToken
    ) => aggregationRequestValidator.ValidateAsync(new AggregationRequest(filter, limit), cancellationToken);
}
