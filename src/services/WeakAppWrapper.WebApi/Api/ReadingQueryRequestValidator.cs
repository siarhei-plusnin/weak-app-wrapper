using FluentValidation;
using FluentValidation.Results;
using WeakAppWrapper.WebApi.Models;

namespace WeakAppWrapper.WebApi.Api;

public sealed class ReadingQueryRequestValidator : AbstractValidator<ReadingQueryRequest>
{
    public ReadingQueryRequestValidator(IValidator<ReadingFilter> filterValidator)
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

        RuleFor(request => request.Page)
            .GreaterThanOrEqualTo(1)
            .WithMessage("Page must be greater than or equal to 1.")
            .OverridePropertyName("page");

        RuleFor(request => request.PageSize)
            .InclusiveBetween(1, ReadingQueryRequest.MaximumPageSize)
            .WithMessage($"Page size must be between 1 and {ReadingQueryRequest.MaximumPageSize}.")
            .OverridePropertyName("pageSize");

        RuleFor(request => request.Page)
            .Must((request, page) => (long)(page - 1) * request.PageSize <= ReadingQueryRequest.MaximumPageOffset)
            .When(request => request.Page >= 1 && request.PageSize is >= 1 and <= ReadingQueryRequest.MaximumPageSize)
            .WithMessage("The requested page offset is too large.")
            .OverridePropertyName("page");
    }
}
