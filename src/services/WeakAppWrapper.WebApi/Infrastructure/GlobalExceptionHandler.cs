using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace WeakAppWrapper.WebApi.Infrastructure;

public sealed class GlobalExceptionHandler(
    ILogger<GlobalExceptionHandler> logger,
    IProblemDetailsService problemDetailsService
) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken
    )
    {
        if (httpContext.Response.HasStarted)
        {
            return false;
        }

        bool isBadRequest = exception is BadHttpRequestException;
        if (isBadRequest)
        {
            logger.InvalidRequest(exception, httpContext.Request.Method, httpContext.Request.Path);
        }
        else
        {
            logger.UnhandledException(exception, httpContext.Request.Method, httpContext.Request.Path);
        }

        ProblemDetails problemDetails = new()
        {
            Status = isBadRequest ? StatusCodes.Status400BadRequest : StatusCodes.Status500InternalServerError,
            Title = isBadRequest ? "Invalid request." : "An unexpected error occurred.",
            Instance = httpContext.Request.Path,
        };

        httpContext.Response.StatusCode = problemDetails.Status ?? StatusCodes.Status500InternalServerError;
        await problemDetailsService.WriteAsync(
            new ProblemDetailsContext
            {
                HttpContext = httpContext,
                Exception = exception,
                ProblemDetails = problemDetails,
            }
        );
        return true;
    }
}

internal static partial class GlobalExceptionHandlerLogs
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Invalid request for {Method} {Path}")]
    internal static partial void InvalidRequest(this ILogger logger, Exception exception, string method, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception for {Method} {Path}")]
    internal static partial void UnhandledException(
        this ILogger logger,
        Exception exception,
        string method,
        string path
    );
}
