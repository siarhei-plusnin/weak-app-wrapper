using System.Diagnostics;
using HotChocolate;

namespace WeakAppWrapper.WebApi.GraphQL;

public sealed class GraphQLErrorFilter(ILogger<GraphQLErrorFilter> logger) : IErrorFilter
{
    public IError OnError(IError error)
    {
        if (error.Code == "BAD_USER_INPUT" || error.Exception is null)
        {
            return string.IsNullOrEmpty(error.Code) ? error.WithCode("BAD_USER_INPUT") : error;
        }

        GraphQLErrorFilterLogs.UnhandledError(
            logger,
            error.Exception,
            error.Path is null ? "unknown" : string.Join('.', error.Path)
        );

        Dictionary<string, object?> extensions = new() { ["traceId"] = Activity.Current?.Id };

        return error
            .WithMessage("An unexpected error occurred.")
            .WithCode("INTERNAL_SERVER_ERROR")
            .WithExtensions(extensions);
    }
}

internal static partial class GraphQLErrorFilterLogs
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled GraphQL error at {Path}")]
    internal static partial void UnhandledError(ILogger logger, Exception exception, string path);
}
