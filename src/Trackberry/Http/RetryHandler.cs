using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Trackberry.Http
{
    /// <summary>
    /// Retries a request on 429, 502, 503, 504, a connection failure, a timed-out try, and
    /// the 409 <c>idempotency_key_in_progress</c> (the first request with the key is still
    /// running). Waits <c>Retry-After</c> when the answer has it, else an exponential backoff
    /// with full jitter (up to 0.5 s, 1 s, 2 s, ..., capped). A <c>GET</c> always retries; a
    /// write only when it carries an <c>Idempotency-Key</c>, which makes the retry safe.
    /// </summary>
    internal sealed class RetryHandler : DelegatingHandler
    {
        private static readonly TimeSpan BaseDelay = TimeSpan.FromMilliseconds(500);

        private readonly int _maxRetries;
        private readonly TimeSpan _maxDelay;
        private readonly TimeSpan _timeout;

        internal RetryHandler(int maxRetries, TimeSpan maxDelay, TimeSpan timeout)
        {
            _maxRetries = Math.Max(0, maxRetries);
            _maxDelay = maxDelay;
            _timeout = timeout;
        }

        /// <summary>Waits between tries. Replaced in tests.</summary>
        internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

        /// <summary>A number in [0, 1) for the jitter. Replaced in tests.</summary>
        internal Func<double> Random { get; set; } = () => System.Random.Shared.NextDouble();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var retryable = !Operations.IsWrite(request) || request.Headers.Contains(Operations.IdempotencyKeyHeader);
            var maxRetries = retryable ? _maxRetries : 0;

            // A body is sent again on a retry: buffer it so a stream can be read twice.
            if (maxRetries > 0 && request.Content != null)
                await request.Content.LoadIntoBufferAsync().ConfigureAwait(false);

            for (var attempt = 0; ; attempt++)
            {
                HttpResponseMessage? response = null;
                using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    if (_timeout != Timeout.InfiniteTimeSpan)
                        attemptCts.CancelAfter(_timeout);
                    try
                    {
                        response = await base.SendAsync(request, attemptCts.Token).ConfigureAwait(false);
                        // Read the body within the try, so the timeout covers it and a connection
                        // dropped mid-body is retried like any other connection failure. (The
                        // generated methods buffer the whole body anyway.)
                        await BufferAsync(response, attemptCts.Token).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is HttpRequestException || e is IOException)
                    {
                        response?.Dispose();
                        if (attempt >= maxRetries)
                            throw;
                        await Delay(Backoff(attempt), cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
                    {
                        // The try timed out, not the caller.
                        response?.Dispose();
                        if (attempt < maxRetries)
                        {
                            await Delay(Backoff(attempt), cancellationToken).ConfigureAwait(false);
                            continue;
                        }
                        throw new TimeoutException($"The request to {request.RequestUri} took longer than {_timeout.TotalSeconds:0.#} s.", e);
                    }
                    catch
                    {
                        response?.Dispose();
                        throw;
                    }
                }

                if (attempt >= maxRetries || !await IsRetryableAsync(response, cancellationToken).ConfigureAwait(false))
                    return response;

                var retryAfter = RetryAfter(response);
                if (retryAfter is { } wait && wait > _maxDelay)
                    return response;  // Too long to wait here: the caller gets the error with RetryAfter.

                response.Dispose();
                await Delay(retryAfter ?? Backoff(attempt), cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Full jitter: a random wait between 0 and min(cap, 0.5 s × 2^attempt).</summary>
        internal TimeSpan Backoff(int attempt)
        {
            var ceiling = BaseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(attempt, 30));
            ceiling = Math.Min(ceiling, _maxDelay.TotalMilliseconds);
            return TimeSpan.FromMilliseconds(ceiling * Random());
        }

        private static async Task<bool> IsRetryableAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            switch ((int)response.StatusCode)
            {
                case 429:
                case 502:
                case 503:
                case 504:
                    return true;
                case 409:
                    return await ErrorCodeAsync(response, cancellationToken).ConfigureAwait(false) == "idempotency_key_in_progress";
                default:
                    return false;
            }
        }

        private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);  // Already buffered.
            return ErrorBody.Parse(body).Code;
        }

        /// <summary>Replaces the response's content with its bytes, read under the try's token.</summary>
        private static async Task BufferAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            var original = response.Content;
            if (original == null)
                return;
            var bytes = await original.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var buffered = new ByteArrayContent(bytes);
            foreach (var header in original.Headers)
                buffered.Headers.TryAddWithoutValidation(header.Key, header.Value);
            response.Content = buffered;
            original.Dispose();
        }

        internal static TimeSpan? RetryAfter(HttpResponseMessage response)
        {
            var header = response.Headers.RetryAfter;
            if (header == null)
                return null;
            if (header.Delta is { } delta)
                return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
            if (header.Date is { } date)
            {
                var wait = date - DateTimeOffset.UtcNow;
                return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
            }
            return null;
        }
    }

    /// <summary>The API's error body, <c>{ "error": { type, code, message, param } }</c>, read leniently.</summary>
    internal readonly struct ErrorBody
    {
        internal string? Type { get; init; }
        internal string? Code { get; init; }
        internal string? Message { get; init; }
        internal string? Param { get; init; }

        internal static ErrorBody Parse(string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return default;
            try
            {
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("error", out var error)
                    || error.ValueKind != JsonValueKind.Object)
                    return default;
                return new ErrorBody
                {
                    Type = StringProperty(error, "type"),
                    Code = StringProperty(error, "code"),
                    Message = StringProperty(error, "message"),
                    Param = StringProperty(error, "param"),
                };
            }
            catch (JsonException)
            {
                return default;  // An HTML error page from a proxy, for example.
            }
        }

        private static string? StringProperty(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
