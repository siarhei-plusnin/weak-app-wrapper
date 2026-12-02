using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WeakAppWrapper.Ingestor.Configuration;
using WeakAppWrapper.Ingestor.Infrastructure;
using Xunit;

namespace WeakAppWrapper.Ingestor.Tests;

public sealed class WeakAppMetersClientTests
{
    [Fact]
    public async Task RedirectsAreNotFollowedAndApiKeyIsOnlyAttachedToTheRequest()
    {
        var requests = new List<HttpRequestMessage>();
        var handler = new CallbackHandler(
            (request, _) =>
            {
                requests.Add(request);
                var response = new HttpResponseMessage(HttpStatusCode.Redirect)
                {
                    Content = new StringContent(string.Empty),
                };
                response.Headers.Location = new Uri("http://other.example/meters");
                return Task.FromResult(response);
            }
        );
        WeakAppConfiguration configuration = TestConfiguration.CreateWeakApp();
        using ServiceProvider serviceProvider = CreateServices(configuration, handler);
        using HttpClient httpClient = serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("WeakApp");
        var client = new WeakAppMetersClient(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            Options.Create(configuration)
        );

        Assert.False(WeakAppHttpClientConfiguration.CreatePrimaryHandler().AllowAutoRedirect);
        Assert.False(httpClient.DefaultRequestHeaders.Contains("X-Api-Key"));

        HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.QueryMetersAsync(CancellationToken.None)
        );

        Assert.Equal(HttpStatusCode.Found, exception.StatusCode);
        Assert.Single(requests);
        Assert.Equal(configuration.ApiKey, Assert.Single(requests[0].Headers.GetValues("X-Api-Key")));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 3)]
    public async Task MaxRetriesControlsTheTotalNumberOfAttempts(int maxRetries, int expectedAttempts)
    {
        int requestCount = 0;
        var handler = new CallbackHandler(
            (_, _) =>
            {
                requestCount++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }
        );
        WeakAppConfiguration configuration = TestConfiguration.CreateWeakApp(maxRetries: maxRetries, delaySeconds: 0);
        using ServiceProvider serviceProvider = CreateServices(configuration, handler);
        var client = new WeakAppMetersClient(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            Options.Create(configuration)
        );

        await Assert.ThrowsAsync<HttpRequestException>(() => client.QueryMetersAsync(CancellationToken.None));

        Assert.Equal(expectedAttempts, requestCount);
    }

    [Fact]
    public async Task ApiKeyIsAttachedToEveryRetry()
    {
        var apiKeys = new List<string?>();
        var handler = new CallbackHandler(
            (request, _) =>
            {
                apiKeys.Add(
                    request.Headers.TryGetValues("X-Api-Key", out IEnumerable<string>? values) ? values.Single() : null
                );
                HttpResponseMessage response =
                    apiKeys.Count == 1
                        ? new(HttpStatusCode.InternalServerError)
                        : new(HttpStatusCode.OK) { Content = new StringContent("[]") };
                return Task.FromResult(response);
            }
        );
        WeakAppConfiguration configuration = TestConfiguration.CreateWeakApp(maxRetries: 1, delaySeconds: 0);
        using ServiceProvider serviceProvider = CreateServices(configuration, handler);
        var client = new WeakAppMetersClient(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            Options.Create(configuration)
        );

        string result = await client.QueryMetersAsync(CancellationToken.None);

        Assert.Equal("[]", result);
        Assert.Equal([configuration.ApiKey, configuration.ApiKey], apiKeys);
    }

    [Fact]
    public async Task ServerRetryAfterDoesNotOverrideTheConfiguredMaximumDelay()
    {
        int requestCount = 0;
        var handler = new CallbackHandler(
            (_, _) =>
            {
                requestCount++;
                var response = new HttpResponseMessage(
                    requestCount == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK
                );
                if (requestCount == 1)
                {
                    response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                        TimeSpan.FromHours(1)
                    );
                    response.Content = new StringContent(string.Empty);
                }
                else
                {
                    response.Content = new StringContent("[]");
                }

                return Task.FromResult(response);
            }
        );
        WeakAppConfiguration configuration = TestConfiguration.CreateWeakApp(
            maxRetries: 1,
            delaySeconds: 1,
            maxDelaySeconds: 1
        );
        using ServiceProvider serviceProvider = CreateServices(configuration, handler);
        var client = new WeakAppMetersClient(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            Options.Create(configuration)
        );
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        string result = await client.QueryMetersAsync(timeout.Token);

        Assert.Equal("[]", result);
        Assert.Equal(2, requestCount);
    }

    [Fact]
    public async Task AttemptTimeoutIsAppliedInsideEachRetry()
    {
        int requestCount = 0;
        var handler = new CallbackHandler(
            async (_, cancellationToken) =>
            {
                requestCount++;
                if (requestCount == 1)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(1500), cancellationToken);
                }

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            }
        );
        WeakAppConfiguration configuration = TestConfiguration.CreateWeakApp(
            maxRetries: 1,
            delaySeconds: 0,
            timeoutSeconds: 1
        );
        using ServiceProvider serviceProvider = CreateServices(configuration, handler);
        var client = new WeakAppMetersClient(
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            Options.Create(configuration)
        );

        string result = await client.QueryMetersAsync(CancellationToken.None);

        Assert.Equal("[]", result);
        Assert.Equal(2, requestCount);
    }

    private static ServiceProvider CreateServices(WeakAppConfiguration configuration, HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        services.AddOptions<WeakAppConfiguration>();
        services.AddSingleton<IOptions<WeakAppConfiguration>>(Options.Create(configuration));
        services.AddWeakAppHttpClient(() => handler);
        return services.BuildServiceProvider();
    }

    private sealed class CallbackHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback
    ) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => callback(request, cancellationToken);
    }
}
