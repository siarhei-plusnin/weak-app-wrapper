using WeakAppWrapper.WebApi.Api;
using WeakAppWrapper.WebApi.Models;
using Xunit;

namespace WeakAppWrapper.WebApi.Tests;

public sealed class ReadingQueryValidationTests
{
    [Fact]
    public void UndefinedMetricKeyIsInvalidInsteadOfThrowing()
    {
        ReadingFilter filter = new(
            Source: null,
            Name: null,
            Type: null,
            MetricKey: (MetricKey)999,
            From: null,
            To: null,
            MinValue: null,
            MaxValue: null
        );

        FluentValidation.Results.ValidationResult result = new ReadingFilterValidator().Validate(filter);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == "metricKey");
    }

    [Fact]
    public void DefaultAggregationWindowFillsMissingBounds()
    {
        DateTimeOffset now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

        ReadingFilter filter = ReadingFilter.Empty.WithDefaultWindow(now, TimeSpan.FromDays(30));

        Assert.Equal(now.AddDays(-30), filter.From);
        Assert.Equal(now, filter.To);
    }

    [Fact]
    public void DefaultAggregationWindowDoesNotOverrideExplicitBounds()
    {
        DateTimeOffset now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset from = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        ReadingFilter filter = ReadingFilter.Empty with { From = from };

        ReadingFilter result = filter.WithDefaultWindow(now, TimeSpan.FromDays(30));

        Assert.Equal(from, result.From);
        Assert.Null(result.To);
    }
}
