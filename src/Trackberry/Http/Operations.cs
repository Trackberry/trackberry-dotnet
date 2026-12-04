using System;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace Trackberry.Http
{
    /// <summary>Recognises the operations the handlers treat differently, by method and path.</summary>
    internal sealed class Operations
    {
        internal const string IdempotencyKeyHeader = "Idempotency-Key";

        // track_shipment, upload_document and simulate_shipment_event keep their own
        // handling of Idempotency-Key (shared by the organization's tokens, no
        // Idempotent-Replayed header): the SDK never makes one up for them.
        // send_webhook_test_event and redeliver_webhook_delivery also keep their key
        // their own way (on the delivery, per endpoint, 30 days), but a random key per
        // call there only makes that call's retries safe, so they get one.
        private static readonly Regex OwnKeyHandling = new Regex(
            "^(/shipments|/documents|/shipments/[^/]+/simulations)/?$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // download_document_file and download_claim_pack.
        private static readonly Regex FileDownload = new Regex(
            "^/(documents|claim_packs)/[^/]+/file/?$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private readonly string _basePath;

        internal Operations(Uri baseUrl)
        {
            _basePath = baseUrl.AbsolutePath.TrimEnd('/');
        }

        internal static bool IsWrite(HttpRequestMessage request) => request.Method != HttpMethod.Get && request.Method != HttpMethod.Head;

        /// <summary>A write the SDK gives an automatic Idempotency-Key.</summary>
        internal bool TakesAutomaticIdempotencyKey(HttpRequestMessage request) =>
            IsWrite(request) && !(request.Method == HttpMethod.Post && OwnKeyHandling.IsMatch(RelativePath(request)));

        internal bool IsFileDownload(HttpRequestMessage request) =>
            request.Method == HttpMethod.Get && FileDownload.IsMatch(RelativePath(request));

        /// <summary>The request's path below the base URL's, e.g. <c>/shipments/shp_1</c>.</summary>
        internal string RelativePath(HttpRequestMessage request)
        {
            var path = request.RequestUri?.AbsolutePath ?? "/";
            if (_basePath.Length > 0 && path.StartsWith(_basePath, StringComparison.Ordinal))
                path = path.Substring(_basePath.Length);
            return path.Length == 0 ? "/" : path;
        }
    }
}
