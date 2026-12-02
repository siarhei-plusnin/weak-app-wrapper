using System.Text.Json;
using FluentValidation.Results;

namespace WeakAppWrapper.WebApi.GraphQL;

public static class GraphQLValidation
{
    public static void ThrowIfInvalid(ValidationResult result)
    {
        if (result.IsValid)
        {
            return;
        }

        string message = string.Join(" ", result.Errors.Select(error => error.ErrorMessage));
        JsonElement validationErrors = JsonSerializer.SerializeToElement(
            result.Errors.Select(error => new
            {
                propertyName = error.PropertyName,
                errorCode = error.ErrorCode,
                message = error.ErrorMessage,
            })
        );

        throw new GraphQLException(
            ErrorBuilder
                .New()
                .SetMessage(message)
                .SetCode("BAD_USER_INPUT")
                .SetExtension("validationErrors", validationErrors)
                .Build()
        );
    }
}
