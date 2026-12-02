using FluentValidation;
using FluentValidation.Results;
using WeakAppWrapper.WebApi.Mappings;
using WeakAppWrapper.WebApi.Models;

namespace WeakAppWrapper.WebApi.Api;

public sealed class LatestReadingQueryParametersValidator
    : ReadingFilterQueryParametersValidator<LatestReadingQueryParameters>
{
    public LatestReadingQueryParametersValidator(IValidator<LatestReadingsRequest> requestValidator)
    {
        RuleFor(parameters => parameters)
            .CustomAsync(
                async (parameters, context, cancellationToken) =>
                {
                    ValidationResult result = await requestValidator.ValidateAsync(
                        parameters.ToLatestReadingsRequest(),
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
