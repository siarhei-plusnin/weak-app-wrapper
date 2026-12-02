using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using WeakAppWrapper.Ingestor.Configuration;
using WeakAppWrapper.Ingestor.Infrastructure;
using Xunit;

namespace WeakAppWrapper.Ingestor.Tests;

public sealed class BufferResponseContentHandlerTests
{
    [Fact]
    public async Task BodyReadFailureIsRetriedInsideTheResiliencePipeline()
    {
        var innerHandler = new FailFirstBodyReadHandler();
        var services = new ServiceCollection();
        services.AddOptions<WeakAppConfiguration>();
        services.AddSingleton<IOptions<WeakAppConfiguration>>(Options.Create(TestConfiguration.CreateWeakApp()));
        services.AddTransient<BufferResponseContentHandler>();
        IHttpClientBuilder httpClient = services
            .AddHttpClient("body-retry")
            .ConfigurePrimaryHttpMessageHandler(() => innerHandler);
        httpClient.AddResilienceHandler("body-retry", builder =>
            builder.AddRetry(new HttpRetryStrategyOptions { MaxRetryAttempts = 1, Delay = TimeSpan.Zero })
        );
        httpClient.AddHttpMessageHandler<BufferResponseContentHandler>();

        using ServiceProvider serviceProvider = services.BuildServiceProvider();
        using HttpClient client = serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("body-retry");
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/meters");

        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"ok\":true}", body);
        Assert.Equal(2, innerHandler.RequestCount);
    }

    [Fact]
    public async Task ContentLengthOverLimitIsRejectedBeforeReadingTheBody()
    {
        var content = new TrackingContent(new byte[17], declaredLength: 17);
        using ServiceProvider serviceProvider = CreateServices(new StubHandler(content), maxResponseBytes: 16);
        using HttpClient client = serviceProvider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient("bounded-response");

        HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetAsync("http://localhost/meters")
        );

        Assert.Contains("Content-Length", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, content.SerializeCount);
    }

    [Fact]
    public async Task ChunkedBodyOverLimitIsRejectedWhileStreaming()
    {
        var content = new TrackingContent(new byte[17], declaredLength: null);
        using ServiceProvider serviceProvider = CreateServices(new StubHandler(content), maxResponseBytes: 16);
        using HttpClient client = serviceProvider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient("bounded-response");

        HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetAsync("http://localhost/meters")
        );

        Assert.Contains("16-byte limit", exception.Message, StringComparison.Ordinal);
        Assert.Equal(1, content.SerializeCount);
    }

    [Fact]
    public async Task BodyExactlyAtTheLimitIsAccepted()
    {
        using ServiceProvider serviceProvider = CreateServices(
            new StubHandler(new ByteArrayContent(new byte[16])),
            maxResponseBytes: 16
        );
        using HttpClient client = serviceProvider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient("bounded-response");

        using HttpResponseMessage response = await client.GetAsync("http://localhost/meters");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(16, (await response.Content.ReadAsByteArrayAsync()).Length);
    }

    private static ServiceProvider CreateServices(HttpMessageHandler innerHandler, int maxResponseBytes)
    {
        var services = new ServiceCollection();
        services.AddOptions<WeakAppConfiguration>();
        services.AddSingleton<IOptions<WeakAppConfiguration>>(
            Options.Create(TestConfiguration.CreateWeakApp(maxResponseBytes: maxResponseBytes))
        );
        services.AddTransient<BufferResponseContentHandler>();
        IHttpClientBuilder httpClient = services
            .AddHttpClient("bounded-response")
            .ConfigurePrimaryHttpMessageHandler(() => innerHandler);
        httpClient.AddHttpMessageHandler<BufferResponseContentHandler>();

        return services.BuildServiceProvider();
    }

    private sealed class FailFirstBodyReadHandler : HttpMessageHandler
    {
        private int _requestCount;

        public int RequestCount => _requestCount;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            _requestCount++;
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Content =
                _requestCount == 1 ? new TruncatedContent() : new StringContent("{\"ok\":true}", Encoding.UTF8);
            return Task.FromResult(response);
        }
    }

    private sealed class TruncatedContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.FromException(new HttpRequestException("simulated response truncation"));

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken cancellationToken
        ) => Task.FromException(new HttpRequestException("simulated response truncation"));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class StubHandler(HttpContent content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            return Task.FromResult(response);
        }
    }

    private sealed class TrackingContent(byte[] content, long? declaredLength) : HttpContent
    {
        private readonly byte[] _content = content;

        public int SerializeCount { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken cancellationToken
        )
        {
            SerializeCount++;
            await stream.WriteAsync(_content, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = declaredLength ?? 0;
            return declaredLength.HasValue;
        }
    }
}
