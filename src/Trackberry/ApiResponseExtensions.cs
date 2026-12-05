using System;
using System.Linq;
using Trackberry.Client;

namespace Trackberry
{
    /// <summary>What the API says about a request in its answer's headers.</summary>
    public static class ApiResponseExtensions
    {
        /// <summary>
        /// True when this answer is the stored first answer to an earlier request with the same
        /// <c>Idempotency-Key</c> (<c>Idempotent-Replayed: true</c>): nothing was done again.
        /// <c>track_shipment</c>, <c>upload_document</c>, <c>simulate_shipment_event</c>,
        /// <c>send_webhook_test_event</c> and <c>redeliver_webhook_delivery</c> never send it; they
        /// handle the key their own way (see their descriptions).
        /// </summary>
        public static bool IsIdempotentReplay(this IApiResponse response) =>
            string.Equals(Header(response, "Idempotent-Replayed"), "true", StringComparison.OrdinalIgnoreCase);

        /// <summary>On a replayed answer, the id of the request that did the work (<c>Original-Request-Id</c>).</summary>
        public static string? OriginalRequestId(this IApiResponse response) => Header(response, "Original-Request-Id");

        /// <summary>This request's id (<c>X-Request-Id</c>), to quote to support.</summary>
        public static string? RequestId(this IApiResponse response) => Header(response, "X-Request-Id");

        /// <summary>The API version the answer was built for (<c>Trackberry-Version</c>).</summary>
        public static string? ApiVersion(this IApiResponse response) => Header(response, "Trackberry-Version");

        private static string? Header(IApiResponse response, string name)
        {
            if (response == null)
                throw new ArgumentNullException(nameof(response));
            return response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
        }
    }
}
