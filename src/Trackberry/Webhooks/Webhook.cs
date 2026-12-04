using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Trackberry.Webhooks
{
    /// <summary>
    /// Checks that a webhook delivery comes from Trackberry (the Standard Webhooks scheme):
    /// <c>webhook-signature</c> holds <c>v1,</c> + base64 HMAC-SHA256 of
    /// <c>"{webhook-id}.{webhook-timestamp}.{body}"</c>, keyed with the endpoint secret
    /// (base64 after <c>whsec_</c>).
    /// </summary>
    public static class Webhook
    {
        /// <summary>How far <c>webhook-timestamp</c> may be from now, either way, by default.</summary>
        public static readonly TimeSpan DefaultTolerance = TimeSpan.FromMinutes(5);

        private const string SecretPrefix = "whsec_";
        private const string SignatureVersion = "v1";

        /// <summary>
        /// Verifies a delivery and returns its event. Pass the raw request body exactly as
        /// received (before any JSON parsing) and the request's headers.
        /// </summary>
        /// <param name="payload">The raw body.</param>
        /// <param name="headers">The request headers; names are matched case-insensitively.</param>
        /// <param name="secret">The endpoint's signing secret, <c>whsec_...</c>.</param>
        /// <param name="tolerance">How old (or how far ahead) the timestamp may be; default 5 minutes.</param>
        /// <exception cref="WebhookVerificationException">A header is missing, the timestamp is out of tolerance, or no signature matches.</exception>
        public static WebhookEvent Verify(string payload, IEnumerable<KeyValuePair<string, string>> headers, string secret, TimeSpan? tolerance = null)
        {
            if (headers == null)
                throw new ArgumentNullException(nameof(headers));
            var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in headers)
                byName[header.Key] = header.Value;
            byName.TryGetValue("webhook-id", out var id);
            byName.TryGetValue("webhook-timestamp", out var timestamp);
            byName.TryGetValue("webhook-signature", out var signature);
            return Verify(payload, id, timestamp, signature, secret, tolerance);
        }

        /// <summary>Verifies a delivery from its three headers' values and returns its event.</summary>
        /// <exception cref="WebhookVerificationException">A header is missing, the timestamp is out of tolerance, or no signature matches.</exception>
        public static WebhookEvent Verify(string payload, string? webhookId, string? webhookTimestamp, string? webhookSignature, string secret, TimeSpan? tolerance = null) =>
            Verify(payload, webhookId, webhookTimestamp, webhookSignature, secret, tolerance ?? DefaultTolerance, DateTimeOffset.UtcNow);

        internal static WebhookEvent Verify(string payload, string? webhookId, string? webhookTimestamp, string? webhookSignature, string secret, TimeSpan tolerance, DateTimeOffset now)
        {
            if (payload == null)
                throw new ArgumentNullException(nameof(payload));
            if (string.IsNullOrEmpty(webhookId))
                throw new WebhookVerificationException("Missing webhook-id header.");
            if (string.IsNullOrEmpty(webhookTimestamp))
                throw new WebhookVerificationException("Missing webhook-timestamp header.");
            if (string.IsNullOrEmpty(webhookSignature))
                throw new WebhookVerificationException("Missing webhook-signature header.");

            if (!long.TryParse(webhookTimestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
                throw new WebhookVerificationException("webhook-timestamp is not a number of seconds.");
            DateTimeOffset sentAt;
            try
            {
                sentAt = DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
            catch (ArgumentOutOfRangeException)
            {
                throw new WebhookVerificationException("webhook-timestamp is out of range.");
            }
            if ((now - sentAt).Duration() > tolerance)
                throw new WebhookVerificationException("webhook-timestamp is too far from now: a replay, or a clock out of sync.");

            var expected = Hmac(secret, webhookId!, webhookTimestamp!, payload);
            foreach (var candidate in webhookSignature!.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var comma = candidate.IndexOf(',');
                if (comma < 0 || candidate.Substring(0, comma) != SignatureVersion)
                    continue;
                byte[] given;
                try
                {
                    given = Convert.FromBase64String(candidate.Substring(comma + 1));
                }
                catch (FormatException)
                {
                    continue;
                }
                if (CryptographicOperations.FixedTimeEquals(given, expected))
                    return WebhookEvent.Parse(payload);
            }
            throw new WebhookVerificationException("No webhook-signature matches: wrong secret, or the body was changed.");
        }

        /// <summary>
        /// The <c>webhook-signature</c> value Trackberry would send for this delivery. For tests of
        /// your own endpoint.
        /// </summary>
        public static string Sign(string secret, string webhookId, long webhookTimestamp, string payload) =>
            SignatureVersion + "," + Convert.ToBase64String(Hmac(secret, webhookId, webhookTimestamp.ToString(CultureInfo.InvariantCulture), payload));

        private static byte[] Hmac(string secret, string id, string timestamp, string payload)
        {
            using var hmac = new HMACSHA256(SecretKey(secret));
            return hmac.ComputeHash(Encoding.UTF8.GetBytes($"{id}.{timestamp}.{payload}"));
        }

        private static byte[] SecretKey(string secret)
        {
            if (string.IsNullOrEmpty(secret))
                throw new ArgumentException("The webhook secret is empty.", nameof(secret));
            var encoded = secret.StartsWith(SecretPrefix, StringComparison.Ordinal) ? secret.Substring(SecretPrefix.Length) : secret;
            try
            {
                return Convert.FromBase64String(encoded);
            }
            catch (FormatException e)
            {
                throw new ArgumentException("The webhook secret is not whsec_ followed by base64.", nameof(secret), e);
            }
        }
    }

    /// <summary>A webhook delivery that cannot be trusted: do not act on it, answer 400.</summary>
    public class WebhookVerificationException : Exception
    {
        /// <inheritdoc />
        public WebhookVerificationException(string message) : base(message) { }
    }
}
