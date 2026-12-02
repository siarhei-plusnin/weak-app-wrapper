using FluentValidation;
using FluentValidation.Results;
using WeakAppWrapper.WebApi.Models;

namespace WeakAppWrapper.WebApi.Api;

public sealed class AggregationRequestValidator : AbstractValidator<AggregationRequest>
{
    public AggregationRequestValidator(IValidator<ReadingFilter> filterValidator)
    {
        RuleFor(request => request)
            .CustomAsync(
                async (request, context, cancellationToken) =>
                {
                    ValidationResult result = await filterValidator.ValidateAsync(request.Filter, cancellationToken);

                    foreach (ValidationFailure failure in result.Errors)
                    {
                        context.AddFailure(failure.PropertyName, failure.ErrorMessage);
                    }
                }
            );

        RuleFor(request => request.Limit)
            .InclusiveBetween(1, ReadingQueryRequest.MaximumAggregationLimit)
            .WithMessage($"Limit must be between 1 and {ReadingQueryRequest.MaximumAggregationLimit}.")
            .OverridePropertyName("limit");
    }
}
