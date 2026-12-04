using System;
using System.Net.Http;

namespace Trackberry
{
    /// <summary>Settings for a <see cref="TrackberryClient"/>.</summary>
    public sealed class TrackberryOptions
    {
        /// <summary>The environment variable read when <see cref="ApiToken"/> is not set.</summary>
        public const string TokenEnvironmentVariable = "TRACKBERRY_API_TOKEN";

        /// <summary>
        /// The API token (<c>tb_...</c>), sent as <c>Authorization: Bearer</c>. When null,
        /// the client reads <c>TRACKBERRY_API_TOKEN</c>. Never logged.
        /// </summary>
        public string? ApiToken { get; set; }

        /// <summary>The API's base URL. Defaults to <c>https://trackberry.com/api/v1</c>.</summary>
        public Uri BaseUrl { get; set; } = new Uri("https://trackberry.com/api/v1");

        /// <summary>
        /// The <c>Trackberry-Version</c> header sent on every request: by default the API
        /// version this SDK release was generated from (<see cref="TrackberryClient.ApiVersion"/>),
        /// so answers keep the shape the SDK was built for even after the organization's pin
        /// moves. Set it to null to send no header and get the organization's pinned version.
        /// A generated method's <c>trackberryVersion</c> argument still wins for that call.
        /// </summary>
        public string? ApiVersion { get; set; } = TrackberryClient.ApiVersion;

        /// <summary>
        /// How many times a failed request is retried (429, 502, 503, 504, a connection
        /// failure or timeout, and a 409 <c>idempotency_key_in_progress</c>). Default 3; 0 turns
        /// retries off. A <c>GET</c> is always retried; a write only when it carries an
        /// <c>Idempotency-Key</c>.
        /// </summary>
        public int MaxRetries { get; set; } = 3;

        /// <summary>
        /// The longest wait between two tries (default 30 seconds). The exponential backoff is
        /// capped at it, and a <c>Retry-After</c> longer than it is not waited for: the error is
        /// thrown with <see cref="TrackberryException.RetryAfter"/> set instead.
        /// </summary>
        public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>How long one try may take before it counts as a failed connection. Default 100 seconds.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(100);

        /// <summary>
        /// The innermost handler requests go through, for a proxy, custom TLS settings or tests.
        /// The client does not dispose it. Default: a <see cref="SocketsHttpHandler"/>.
        /// </summary>
        public HttpMessageHandler? HttpMessageHandler { get; set; }

        internal TrackberryOptions Clone() => (TrackberryOptions)MemberwiseClone();
    }
}
