using Microsoft.EntityFrameworkCore;
using WeakAppWrapper.Persistence.Infrastructure.Persistence;
using WeakAppWrapper.WebApi.Models;

namespace WeakAppWrapper.WebApi.Api.Endpoints;

public static partial class HealthEndpoint
{
    public static RouteGroupBuilder MapHealthEndpoint(this RouteGroupBuilder api)
    {
        api.MapGet(
                "/health",
                async (ApplicationDbContext db, ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
                {
                    ILogger logger = loggerFactory.CreateLogger("WeakAppWrapper.WebApi.Health");
                    try
                    {
                        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM readings LIMIT 1", cancellationToken);

                        return Results.Ok(new HealthResponse("healthy", "connected"));
                    }
                    catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        HealthEndpointLogs.DatabaseUnavailable(logger, exception);
                        return Unavailable();
                    }
                }
            )
            .WithName("GetApiHealth")
            .WithSummary("Check API and PostgreSQL schema connectivity.")
            .Produces<HealthResponse>(StatusCodes.Status200OK)
            .Produces<HealthResponse>(StatusCodes.Status503ServiceUnavailable);

        return api;
    }

    private static IResult Unavailable() =>
        Results.Json(
            new HealthResponse("unhealthy", "unavailable"),
            statusCode: StatusCodes.Status503ServiceUnavailable
        );
}

internal static partial class HealthEndpointLogs
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Web API readiness check failed")]
    internal static partial void DatabaseUnavailable(ILogger logger, Exception exception);
}
