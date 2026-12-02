using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using WeakAppWrapper.Ingestor.Configuration;

namespace WeakAppWrapper.Ingestor.Infrastructure;

internal static class WeakAppHttpClientConfiguration
{
    internal static IHttpClientBuilder AddWeakAppHttpClient(
        this IServiceCollection services,
        Func<HttpMessageHandler>? primaryHandlerFactory = null
    )
    {
        services.AddTransient<BufferResponseContentHandler>();

        IHttpClientBuilder httpClientBuilder = services.AddHttpClient(
            WeakAppMetersClient.HttpClientName,
            (serviceProvider, client) =>
            {
                WeakAppConfiguration configuration = serviceProvider
                    .GetRequiredService<IOptions<WeakAppConfiguration>>()
                    .Value;
                ConfigureHttpClient(client, configuration);
            }
        );

        httpClientBuilder.ConfigurePrimaryHttpMessageHandler(primaryHandlerFactory ?? CreatePrimaryHandler);
        httpClientBuilder.AddResilienceHandler("WeakApp", (resilienceBuilder, context) =>
        {
            WeakAppConfiguration configuration = context
                .ServiceProvider.GetRequiredService<IOptions<WeakAppConfiguration>>()
                .Value;
            ConfigureResilience(resilienceBuilder, configuration);
        });

        // Add after the resilience handler so response-body reads are inside its retry/timeout scope.
        httpClientBuilder.AddHttpMessageHandler<BufferResponseContentHandler>();
        return httpClientBuilder;
    }

    internal static SocketsHttpHandler CreatePrimaryHandler() => new() { AllowAutoRedirect = false };

    internal static void ConfigureHttpClient(HttpClient client, WeakAppConfiguration configuration)
    {
        client.BaseAddress = new Uri(configuration.BaseUrl, UriKind.Absolute);
        client.Timeout = Timeout.InfiniteTimeSpan;
    }

    internal static void ConfigureResilience(
        ResiliencePipelineBuilder<HttpResponseMessage> resilienceBuilder,
        WeakAppConfiguration configuration
    )
    {
        if (configuration.Retry.MaxRetries > 0)
        {
            resilienceBuilder.AddRetry(
                new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = configuration.Retry.MaxRetries,
                    Delay = TimeSpan.FromSeconds(configuration.Retry.DelaySeconds),
                    MaxDelay = TimeSpan.FromSeconds(configuration.Retry.MaxDelaySeconds),
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,
                    ShouldRetryAfterHeader = false,
                }
            );
        }

        // Registered inside the retry strategy, so this timeout applies to each attempt.
        resilienceBuilder.AddTimeout(TimeSpan.FromSeconds(configuration.TimeoutSeconds));
    }
}
