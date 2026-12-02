using FluentValidation;
using FluentValidation.Results;
using WeakAppWrapper.WebApi.Mappings;
using WeakAppWrapper.WebApi.Models;

namespace WeakAppWrapper.WebApi.Api;

public abstract class AggregationQueryParametersValidator<T> : ReadingFilterQueryParametersValidator<T>
    where T : AggregationQueryParameters
{
    protected AggregationQueryParametersValidator(IValidator<AggregationRequest> requestValidator)
    {
        RuleFor(parameters => parameters)
            .CustomAsync(
                async (parameters, context, cancellationToken) =>
                {
                    ValidationResult result = await requestValidator.ValidateAsync(
                        parameters.ToAggregationRequest(),
                        cancellationToken
                    );

                    foreach (ValidationFailure failure in result.Errors)
                    {
                        context.AddFailure(failure.PropertyName, failure.ErrorMessage);
                    }
                }
            );
    }
}

public sealed class LocationAggregationQueryParametersValidator
    : AggregationQueryParametersValidator<LocationAggregationQueryParameters>
{
    public LocationAggregationQueryParametersValidator(IValidator<AggregationRequest> requestValidator)
        : base(requestValidator) { }
}

public sealed class TypeAggregationQueryParametersValidator
    : AggregationQueryParametersValidator<TypeAggregationQueryParameters>
{
    public TypeAggregationQueryParametersValidator(IValidator<AggregationRequest> requestValidator)
        : base(requestValidator) { }
}

public sealed class TimeAggregationQueryParametersValidator
    : AggregationQueryParametersValidator<TimeAggregationQueryParameters>
{
    public TimeAggregationQueryParametersValidator(IValidator<AggregationRequest> requestValidator)
        : base(requestValidator)
    {
        RuleFor(parameters => parameters.Bucket)
            .Must(value => ReadingQueryParser.TryParseTimeBucket(value, out _))
            .WithMessage("Supported time buckets are minute, hour, and day.")
            .OverridePropertyName("bucket");
    }
}
