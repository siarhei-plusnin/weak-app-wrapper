using Microsoft.Extensions.Options;
using WeakAppWrapper.Ingestor.Configuration;

namespace WeakAppWrapper.Ingestor.Infrastructure;

/// <summary>
/// Buffers response bodies inside the HttpMessageHandler pipeline so resilience handlers can retry
/// failures that occur while reading a body, not just failures returned with the response headers.
/// </summary>
public sealed class BufferResponseContentHandler(IOptions<WeakAppConfiguration> options) : DelegatingHandler
{
    private readonly int _maxResponseBytes = options.Value.MaxResponseBytes;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
        HttpContent? originalContent = response.Content;

        if (originalContent is null)
        {
            return response;
        }

        long? contentLength = originalContent.Headers.ContentLength;
        if (contentLength > _maxResponseBytes)
        {
            response.Dispose();
            throw new HttpRequestException(
                $"WeakApp response Content-Length {contentLength} exceeds the {_maxResponseBytes}-byte limit"
            );
        }

        try
        {
            using var buffer = new BoundedMemoryStream(
                contentLength is > 0 ? (int)contentLength.Value : 0,
                _maxResponseBytes
            );
            await originalContent.CopyToAsync(buffer, cancellationToken);

            byte[] content = buffer.ToArray();
            var bufferedContent = new ByteArrayContent(content);

            foreach (KeyValuePair<string, IEnumerable<string>> header in originalContent.Headers)
            {
                bufferedContent.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            response.Content = bufferedContent;
            originalContent.Dispose();

            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private sealed class BoundedMemoryStream(int capacity, int maximumLength) : MemoryStream(capacity)
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            EnsureCapacity(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            EnsureCapacity(buffer.Length);
            base.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            EnsureCapacity(count);
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureCapacity(buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
        }

        public override void WriteByte(byte value)
        {
            EnsureCapacity(1);
            base.WriteByte(value);
        }

        private void EnsureCapacity(int count)
        {
            if (count > maximumLength - Length)
            {
                throw new HttpRequestException($"WeakApp response body exceeds the {maximumLength}-byte limit");
            }
        }
    }
}
