using System.Text.Json;
using HotChocolate;
using Microsoft.Extensions.Logging.Abstractions;
using WeakAppWrapper.WebApi.GraphQL;
using Xunit;

namespace WeakAppWrapper.WebApi.Tests;

public sealed class GraphQLErrorFilterTests
{
    [Fact]
    public void UnexpectedErrorsAreSanitized()
    {
        GraphQLErrorFilter filter = new(NullLogger<GraphQLErrorFilter>.Instance);
        IError error = ErrorBuilder
            .New()
            .SetMessage("database secret")
            .SetException(new InvalidOperationException("database secret"))
            .Build();

        IError result = filter.OnError(error);

        Assert.Equal("An unexpected error occurred.", result.Message);
        Assert.Equal("INTERNAL_SERVER_ERROR", result.Code);
        Assert.DoesNotContain("database secret", JsonSerializer.Serialize(result.Extensions));
    }

    [Fact]
    public void InputErrorsWithoutCodesAreMarkedAsBadInput()
    {
        GraphQLErrorFilter filter = new(NullLogger<GraphQLErrorFilter>.Instance);
        IError error = ErrorBuilder.New().SetMessage("Invalid timestamp.").Build();

        IError result = filter.OnError(error);

        Assert.Equal("Invalid timestamp.", result.Message);
        Assert.Equal("BAD_USER_INPUT", result.Code);
    }
}
