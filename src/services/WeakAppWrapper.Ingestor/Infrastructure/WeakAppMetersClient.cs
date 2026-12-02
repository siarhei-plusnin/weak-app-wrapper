using Microsoft.Extensions.Options;
using WeakAppWrapper.Ingestor.Application;
using WeakAppWrapper.Ingestor.Configuration;

namespace WeakAppWrapper.Ingestor.Infrastructure;

public sealed class WeakAppMetersClient(IHttpClientFactory httpClientFactory, IOptions<WeakAppConfiguration> options)
    : IWeakAppMetersClient
{
    internal const string HttpClientName = "WeakApp";
    private const int MaxErrorBodyCharacters = 512;

    public async Task<string> QueryMetersAsync(CancellationToken cancellationToken)
    {
        WeakAppConfiguration configuration = options.Value;
        using HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, "meters");
        request.Headers.Add("X-Api-Key", configuration.ApiKey);

        using HttpResponseMessage response = await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken
        );

        if (!response.IsSuccessStatusCode)
        {
            string errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            string bodyDetail = string.IsNullOrEmpty(errorBody) ? string.Empty : $": {TruncateForLog(errorBody)}";
            throw new HttpRequestException(
                $"WeakApp returned non-success status {(int)response.StatusCode} ({response.StatusCode}){bodyDetail}",
                null,
                response.StatusCode
            );
        }

        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private static string TruncateForLog(string body)
    {
        string singleLine = body.ReplaceLineEndings(" ");
        return singleLine.Length <= MaxErrorBodyCharacters ? singleLine : $"{singleLine[..MaxErrorBodyCharacters]}…";
    }
}
