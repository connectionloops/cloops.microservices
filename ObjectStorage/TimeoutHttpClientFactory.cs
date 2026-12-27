using System.Net;
using Amazon.Runtime;

namespace CLOOPS.microservices;

/// <summary>
/// Bounds every S3 request, because the S3 SDK itself waits forever. A request gets the base timeout
/// to be answered in full, plus time for its own body. Only reading a downloaded object is not limited.
/// </summary>
internal sealed class TimeoutHttpClientFactory(TimeSpan timeout, int? maxConnections) : HttpClientFactory
{
    public override HttpClient CreateHttpClient(IClientConfig clientConfig) =>
        new(new TimeoutHandler(timeout)
        {
            InnerHandler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false, // S3 redirects must be signed again by the SDK.
                AutomaticDecompression = DecompressionMethods.None,
                MaxConnectionsPerServer = maxConnections ?? int.MaxValue,
            },
        })
        { Timeout = Timeout.InfiniteTimeSpan };

    private sealed class TimeoutHandler(TimeSpan timeout) : DelegatingHandler
    {
        private const double SlowestUploadBytesPerSecond = 64 * 1024;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var allowed = timeout + TimeSpan.FromSeconds((request.Content?.Headers.ContentLength ?? 0) / SlowestUploadBytesPerSecond);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(allowed);
            try
            {
                var response = await base.SendAsync(request, limit.Token).ConfigureAwait(false);
                if (!IsDownload(request, response)) await response.Content.LoadIntoBufferAsync(limit.Token).ConfigureAwait(false);
                return response;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Not a TimeoutException, which the SDK would retry twice, tripling the wait.
                throw new AmazonClientException($"Object storage did not answer within {allowed.TotalSeconds:0}s.");
            }
        }

        /// <summary>The only GET requests this client sends are downloads and listings.</summary>
        private static bool IsDownload(HttpRequestMessage request, HttpResponseMessage response) =>
            request.Method == HttpMethod.Get
            && response.IsSuccessStatusCode
            && !request.RequestUri!.Query.Contains("list-type=", StringComparison.Ordinal);
    }
}
