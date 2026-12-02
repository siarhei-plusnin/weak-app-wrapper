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

public sealed class ReadingQuery(
    IDbContextFactory<ApplicationDbContext> contextFactory,
    IValidator<ReadingQueryRequest> queryRequestValidator,
    IValidator<LatestReadingsRequest> latestReadingsRequestValidator,
    IValidator<LatestMetricValuesRequest> latestMetricValuesRequestValidator
)
{
    [Cost(10)]
    public async Task<ReadingPageGraph> GetReadingsAsync(
        ReadingFilterInput? filter,
        int page = 1,
        int pageSize = ReadingQueryRequest.DefaultPageSize,
        ReadingSortField sortBy = ReadingSortField.CapturedAt,
        ReadingSortDirection sortDirection = ReadingSortDirection.Descending,
        CancellationToken cancellationToken = default
    )
    {
        ReadingQueryRequest request = new(
            filter?.ToReadingFilter() ?? ReadingFilter.Empty,
            page,
            pageSize,
            sortBy,
            sortDirection
        );
        GraphQLValidation.ThrowIfInvalid(await queryRequestValidator.ValidateAsync(request, cancellationToken));

        ReadingPageSpecification pageSpecification = new(
            request.Filter,
            request.SortBy,
            request.SortDirection,
            request.Page,
            request.PageSize
        );
        await using ApplicationDbContext db = await contextFactory.CreateDbContextAsync(cancellationToken);

        long totalCount = await db.Apply(pageSpecification, criteriaOnly: true).LongCountAsync(cancellationToken);
        List<ReadingProjection> rows = await db.Apply(pageSpecification).ToListAsync(cancellationToken);
        ReadingResponse[] items = rows.Select(row => row.ToReadingResponse()).ToArray();

        return new ReadingPageResponse(items, totalCount, request.Page, request.PageSize).ToGraphPage();
    }

    [Cost(20)]
    public async Task<IReadOnlyList<GraphReading>> GetLatestReadingsAsync(
        ReadingFilterInput? filter,
        int limit = ReadingQueryRequest.DefaultLatestLimit,
        CancellationToken cancellationToken = default
    )
    {
        LatestReadingsRequest request = new(filter?.ToReadingFilter() ?? ReadingFilter.Empty, limit);
        GraphQLValidation.ThrowIfInvalid(
            await latestReadingsRequestValidator.ValidateAsync(request, cancellationToken)
        );

        await using ApplicationDbContext db = await contextFactory.CreateDbContextAsync(cancellationToken);
        List<ReadingProjection> rows = await db.Apply(new LatestReadingsSpecification(request.Filter, request.Limit))
            .ToListAsync(cancellationToken);
        return rows.Select(row => row.ToReadingResponse().ToGraphReading()).ToArray();
    }

    [Cost(20)]
    public async Task<IReadOnlyList<LatestMetricValueResponse>> GetLatestValuesAsync(
        MetricKey metricKey,
        ReadingFilterInput? filter,
        int limit = ReadingQueryRequest.DefaultLatestLimit,
        CancellationToken cancellationToken = default
    )
    {
        LatestMetricValuesRequest request = new(metricKey, filter?.ToReadingFilter() ?? ReadingFilter.Empty, limit);
        GraphQLValidation.ThrowIfInvalid(
            await latestMetricValuesRequestValidator.ValidateAsync(request, cancellationToken)
        );

        ReadingFilter readingFilter = request.Filter with { MetricKey = metricKey };
        await using ApplicationDbContext db = await contextFactory.CreateDbContextAsync(cancellationToken);
        List<ReadingProjection> rows = await db.Apply(new LatestReadingsSpecification(readingFilter, request.Limit))
            .ToListAsync(cancellationToken);
        MetricDefinition definition = MetricCatalog.GetDefinition(metricKey);
        return rows.Select(row => row.ToReadingResponse().ToLatestMetricValue(definition)).ToArray();
    }
}
