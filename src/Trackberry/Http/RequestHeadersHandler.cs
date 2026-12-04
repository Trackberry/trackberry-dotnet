using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace Trackberry.Http
{
    /// <summary>
    /// Outermost handler: sets the headers every request carries, once, before any retry.
    /// The token, the pinned <c>Trackberry-Version</c>, the User-Agent, an automatic
    /// <c>Idempotency-Key</c> on writes (kept across the retries below), and a file
    /// download's Accept.
    /// </summary>
    internal sealed class RequestHeadersHandler : DelegatingHandler
    {
        internal const string VersionHeader = "Trackberry-Version";

        private readonly string _token;
        private readonly string? _apiVersion;
        private readonly Operations _operations;

        internal RequestHeadersHandler(string token, string? apiVersion, Operations operations)
        {
            _token = token;
            _apiVersion = string.IsNullOrWhiteSpace(apiVersion) ? null : apiVersion;
            _operations = operations;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization ??= new AuthenticationHeaderValue("Bearer", _token);

            if (_apiVersion != null && !request.Headers.Contains(VersionHeader))
                request.Headers.TryAddWithoutValidation(VersionHeader, _apiVersion);

            request.Headers.UserAgent.Clear();
            request.Headers.TryAddWithoutValidation("User-Agent", TrackberryClient.UserAgent);

            if (_operations.TakesAutomaticIdempotencyKey(request) && !request.Headers.Contains(Operations.IdempotencyKeyHeader))
                request.Headers.TryAddWithoutValidation(Operations.IdempotencyKeyHeader, Guid.NewGuid().ToString());

            // The generated client asks a file download for JSON only (it prefers JSON
            // whenever any answer has it). The API ignores Accept there, a proxy may not.
            if (_operations.IsFileDownload(request))
            {
                request.Headers.Accept.Clear();
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}
