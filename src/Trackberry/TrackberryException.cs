using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using Trackberry.Http;

namespace Trackberry
{
    /// <summary>
    /// An answer outside 2xx from the API, after any retries. Branch on <see cref="Code"/>,
    /// show <see cref="Exception.Message"/> to people. Subclasses follow the error's
    /// <see cref="Type"/>: <see cref="AuthenticationException"/>, <see cref="PermissionException"/>,
    /// <see cref="NotFoundException"/>, <see cref="InvalidRequestException"/> (and
    /// <see cref="IdempotencyException"/>), <see cref="RateLimitException"/>.
    /// </summary>
    public class TrackberryException : Exception
    {
        /// <summary>Creates the exception from what the API answered.</summary>
        public TrackberryException(
            HttpStatusCode statusCode,
            string message,
            string? type = null,
            string? code = null,
            string? param = null,
            string? requestId = null,
            TimeSpan? retryAfter = null,
            string? responseBody = null,
            IReadOnlyDictionary<string, IReadOnlyList<string>>? headers = null)
            : base(message)
        {
            StatusCode = statusCode;
            Type = type;
            Code = code;
            Param = param;
            RequestId = requestId;
            RetryAfter = retryAfter;
            ResponseBody = responseBody;
            Headers = headers ?? new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The HTTP status.</summary>
        public HttpStatusCode StatusCode { get; }

        /// <summary>The broad class of the error, e.g. <c>invalid_request_error</c>; null when the body is not the API's error body (a proxy's error page).</summary>
        public string? Type { get; }

        /// <summary>The error code, e.g. <c>not_found</c> or <c>idempotency_key_reused</c>. A plain string: codes the SDK does not know yet arrive as they are.</summary>
        public string? Code { get; }

        /// <summary>The parameter or header the error is about, when there is one.</summary>
        public string? Param { get; }

        /// <summary>The request's id (<c>X-Request-Id</c>), to quote to support.</summary>
        public string? RequestId { get; }

        /// <summary>How long the API asked to wait before trying again (<c>Retry-After</c>), when it said.</summary>
        public TimeSpan? RetryAfter { get; }

        /// <summary>The raw body of the answer.</summary>
        public string? ResponseBody { get; }

        /// <summary>The answer's headers (response and content headers), case-insensitive.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> Headers { get; }

        /// <summary>The <c>Location</c> header, set with <c>idempotency_response_too_large</c> (read the object there instead).</summary>
        public string? Location => Header("Location");

        /// <summary>The first value of a response header, or null.</summary>
        public string? Header(string name) => Headers.TryGetValue(name, out var values) && values.Count > 0 ? values[0] : null;

        internal static TrackberryException FromResponse(HttpResponseMessage response, string? body)
        {
            var error = ErrorBody.Parse(body);
            var headers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in response.Headers)
                headers[header.Key] = header.Value.ToList();
            if (response.Content != null)
                foreach (var header in response.Content.Headers)
                    headers[header.Key] = header.Value.ToList();

            var status = response.StatusCode;
            var message = error.Message ?? $"The API answered {(int)status} {response.ReasonPhrase}".TrimEnd();
            var requestId = headers.TryGetValue("X-Request-Id", out var ids) && ids.Count > 0 ? ids[0] : null;
            var retryAfter = RetryHandler.RetryAfter(response);
            var type = error.Type;

            switch (type ?? TypeForStatus(status))
            {
                case "authentication_error":
                    return new AuthenticationException(status, message, type, error.Code, error.Param, requestId, retryAfter, body, headers);
                case "permission_error":
                    return new PermissionException(status, message, type, error.Code, error.Param, requestId, retryAfter, body, headers);
                case "not_found_error":
                    return new NotFoundException(status, message, type, error.Code, error.Param, requestId, retryAfter, body, headers);
                case "rate_limit_error":
                    return new RateLimitException(status, message, type, error.Code, error.Param, requestId, retryAfter, body, headers);
                case "invalid_request_error":
                    return error.Code != null && error.Code.StartsWith("idempotency_", StringComparison.Ordinal)
                        ? new IdempotencyException(status, message, type, error.Code, error.Param, requestId, retryAfter, body, headers)
                        : new InvalidRequestException(status, message, type, error.Code, error.Param, requestId, retryAfter, body, headers);
                default:
                    return new TrackberryException(status, message, type, error.Code, error.Param, requestId, retryAfter, body, headers);
            }
        }

        // When the body is not the API's (a proxy, a load balancer), the status decides.
        private static string? TypeForStatus(HttpStatusCode status) => (int)status switch
        {
            401 => "authentication_error",
            403 => "permission_error",
            404 => "not_found_error",
            429 => "rate_limit_error",
            400 or 409 or 422 => "invalid_request_error",
            _ => null,
        };
    }

    /// <summary>401: the token is missing, malformed, revoked or expired.</summary>
    public class AuthenticationException : TrackberryException
    {
        /// <inheritdoc />
        public AuthenticationException(HttpStatusCode statusCode, string message, string? type = null, string? code = null, string? param = null, string? requestId = null, TimeSpan? retryAfter = null, string? responseBody = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? headers = null)
            : base(statusCode, message, type, code, param, requestId, retryAfter, responseBody, headers) { }
    }

    /// <summary>403: the token may not do this (a read token writing: <c>insufficient_scope</c>; a billing block).</summary>
    public class PermissionException : TrackberryException
    {
        /// <inheritdoc />
        public PermissionException(HttpStatusCode statusCode, string message, string? type = null, string? code = null, string? param = null, string? requestId = null, TimeSpan? retryAfter = null, string? responseBody = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? headers = null)
            : base(statusCode, message, type, code, param, requestId, retryAfter, responseBody, headers) { }
    }

    /// <summary>404: no such object in the token's organization.</summary>
    public class NotFoundException : TrackberryException
    {
        /// <inheritdoc />
        public NotFoundException(HttpStatusCode statusCode, string message, string? type = null, string? code = null, string? param = null, string? requestId = null, TimeSpan? retryAfter = null, string? responseBody = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? headers = null)
            : base(statusCode, message, type, code, param, requestId, retryAfter, responseBody, headers) { }
    }

    /// <summary>400, 409 and the like: the request cannot be done as sent. <see cref="TrackberryException.Param"/> names the culprit.</summary>
    public class InvalidRequestException : TrackberryException
    {
        /// <inheritdoc />
        public InvalidRequestException(HttpStatusCode statusCode, string message, string? type = null, string? code = null, string? param = null, string? requestId = null, TimeSpan? retryAfter = null, string? responseBody = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? headers = null)
            : base(statusCode, message, type, code, param, requestId, retryAfter, responseBody, headers) { }
    }

    /// <summary>
    /// An <c>Idempotency-Key</c> problem: <c>idempotency_key_reused</c> (400, the key went with
    /// another request), <c>idempotency_response_too_large</c> (409, read the object at
    /// <see cref="TrackberryException.Location"/>), <c>idempotency_key_required</c>, or
    /// <c>idempotency_key_in_progress</c> once the retries are spent.
    /// </summary>
    public class IdempotencyException : InvalidRequestException
    {
        /// <inheritdoc />
        public IdempotencyException(HttpStatusCode statusCode, string message, string? type = null, string? code = null, string? param = null, string? requestId = null, TimeSpan? retryAfter = null, string? responseBody = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? headers = null)
            : base(statusCode, message, type, code, param, requestId, retryAfter, responseBody, headers) { }
    }

    /// <summary>429 after the retries: wait <see cref="TrackberryException.RetryAfter"/> before trying again.</summary>
    public class RateLimitException : TrackberryException
    {
        /// <inheritdoc />
        public RateLimitException(HttpStatusCode statusCode, string message, string? type = null, string? code = null, string? param = null, string? requestId = null, TimeSpan? retryAfter = null, string? responseBody = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? headers = null)
            : base(statusCode, message, type, code, param, requestId, retryAfter, responseBody, headers) { }
    }
}
