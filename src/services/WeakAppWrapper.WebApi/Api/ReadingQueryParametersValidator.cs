using FluentValidation;
using FluentValidation.Results;
using WeakAppWrapper.WebApi.Mappings;
using WeakAppWrapper.WebApi.Models;

namespace WeakAppWrapper.WebApi.Api;

public sealed class ReadingQueryParametersValidator : ReadingFilterQueryParametersValidator<ReadingQueryParameters>
{
    public ReadingQueryParametersValidator(IValidator<ReadingQueryRequest> requestValidator)
    {
        RuleFor(parameters => parameters.SortBy)
            .Must(value => ReadingQueryParser.TryParseSortField(value, out _))
            .WithMessage("Supported sort fields are capturedAt, name, type, and source.")
            .OverridePropertyName("sortBy");

        RuleFor(parameters => parameters.SortDirection)
            .Must(value => ReadingQueryParser.TryParseSortDirection(value, out _))
            .WithMessage("Sort direction must be 'asc' or 'desc'.")
            .OverridePropertyName("sortDirection");

        RuleFor(parameters => parameters)
            .CustomAsync(
                async (parameters, context, cancellationToken) =>
                {
                    ValidationResult result = await requestValidator.ValidateAsync(
                        parameters.ToReadingQueryRequest(),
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
