using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Trackberry.Webhooks
{
    /// <summary>
    /// A verified webhook event: <c>{ id, type, created_at, api_version, livemode, data }</c>.
    /// <see cref="Data"/> is the generated model for its <see cref="Type"/> (for example
    /// <c>shipment.erp_ready</c> gives a <c>Trackberry.Model.ShipmentErpReadyRequest</c>).
    /// </summary>
    /// <remarks>
    /// A webhook speaks the API version its organization is pinned to, not the SDK's: when that
    /// shape cannot be read as the SDK's model, <see cref="Data"/> is null and <see cref="Json"/>
    /// still has the whole event.
    /// </remarks>
    public sealed class WebhookEvent
    {
        private static readonly ConcurrentDictionary<string, Type?> ModelTypes = new ConcurrentDictionary<string, Type?>();

        private WebhookEvent(JsonElement json, object? data)
        {
            Json = json;
            Data = data;
            Id = Text(json, "id");
            Type = Text(json, "type");
            ApiVersion = Text(json, "api_version");
            Livemode = Flag(json, "livemode");
            Test = Flag(json, "test");
            if (DateTimeOffset.TryParse(Text(json, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var createdAt))
                CreatedAt = createdAt;
        }

        /// <summary>The event id (<c>evt_...</c>): deliveries of one event share it, so use it to drop duplicates.</summary>
        public string? Id { get; }

        /// <summary>The event type, e.g. <c>shipment.erp_ready</c>.</summary>
        public string? Type { get; }

        /// <summary>When the event happened.</summary>
        public DateTimeOffset? CreatedAt { get; }

        /// <summary>The API version the payload is shaped by (the organization's pin).</summary>
        public string? ApiVersion { get; }

        /// <summary>False for events from a sandbox organization (also marked by the <c>Trackberry-Sandbox: true</c> header).</summary>
        public bool? Livemode { get; }

        /// <summary>
        /// True for a test delivery sent from settings (also marked by the
        /// <c>Trackberry-Test-Event: true</c> header): its data is made up, so acknowledge it and do not act on it.
        /// </summary>
        public bool? Test { get; }

        /// <summary>The whole event as JSON.</summary>
        public JsonElement Json { get; }

        /// <summary>The event read as the generated model for its type, or null when the type is unknown to this SDK or its shape cannot be read.</summary>
        public object? Data { get; }

        /// <summary>The event read as <typeparamref name="T"/> (a generated webhook model); throws <see cref="JsonException"/> when it does not fit.</summary>
        public T As<T>() => Json.Deserialize<T>(JsonOptions.Provider.Options)
            ?? throw new JsonException($"The event reads as null {typeof(T).Name}.");

        internal static WebhookEvent Parse(string payload)
        {
            JsonElement json;
            try
            {
                using var document = JsonDocument.Parse(payload);
                json = document.RootElement.Clone();
            }
            catch (JsonException e)
            {
                throw new WebhookVerificationException("The signed body is not JSON: " + e.Message);
            }
            return new WebhookEvent(json, ReadData(json));
        }

        /// <summary>The generated model for an event type: <c>shipment.erp_ready</c> is <c>ShipmentErpReadyRequest</c>.</summary>
        internal static Type? ModelType(string eventType) => ModelTypes.GetOrAdd(eventType, type =>
        {
            var name = string.Concat(type.Split('.', '_')
                .Where(part => part.Length > 0)
                .Select(part => char.ToUpperInvariant(part[0]) + part.Substring(1)));
            return typeof(WebhookEvent).Assembly.GetType($"Trackberry.Model.{name}Request", throwOnError: false);
        });

        private static object? ReadData(JsonElement json)
        {
            var type = Text(json, "type");
            var model = type == null ? null : ModelType(type);
            if (model == null)
                return null;
            try
            {
                return json.Deserialize(model, JsonOptions.Provider.Options);
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException || e is FormatException)
            {
                return null;
            }
        }

        private static bool? Flag(JsonElement json, string name) =>
            json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value)
                && (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False)
                ? value.GetBoolean()
                : null;

        private static string? Text(JsonElement json, string name) =>
            json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }
}
