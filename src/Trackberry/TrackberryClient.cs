using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Trackberry.Api;
using Trackberry.Client;
using Trackberry.Http;

namespace Trackberry
{
    /// <summary>
    /// The entry point to the Trackberry API. One property per API section, each the generated
    /// client for it (<see cref="Shipments"/>, <see cref="ShipmentActions"/>, <see cref="Documents"/>, ...),
    /// with the token, the pinned API version, retries, idempotency keys and typed errors applied
    /// to every call. A method returns the generated response: read the object with <c>.Ok()</c>
    /// (or <c>.Created()</c> for a 201). An answer outside 2xx throws a <see cref="TrackberryException"/>.
    /// </summary>
    /// <remarks>Thread-safe. Create one and reuse it; dispose it when done.</remarks>
    public sealed partial class TrackberryClient : IDisposable
    {
        /// <summary>The API version this SDK release was generated from, sent as <c>Trackberry-Version</c> unless <see cref="TrackberryOptions.ApiVersion"/> says otherwise.</summary>
        public const string ApiVersion = SpecVersion.ApiVersion;

        /// <summary>This SDK's version.</summary>
        public static string SdkVersion { get; } = ReadSdkVersion();

        /// <summary>The User-Agent every request carries, so the request log can tell SDK traffic apart.</summary>
        public static string UserAgent { get; } = $"trackberry-dotnet/{SdkVersion}";

        private readonly HttpClient _httpClient;
        private int _sandbox;  // 0 not asked yet, 1 live, 2 sandbox

        /// <summary>A client with the given token (or <c>TRACKBERRY_API_TOKEN</c> when null) and the default options.</summary>
        public TrackberryClient(string? apiToken = null)
            : this(new TrackberryOptions { ApiToken = apiToken })
        {
        }

        /// <summary>A client with the given options.</summary>
        public TrackberryClient(TrackberryOptions options)
            : this(options, null)
        {
        }

        internal TrackberryClient(TrackberryOptions options, Action<RetryHandler>? configureRetries)
        {
            if (options == null)
                throw new ArgumentNullException(nameof(options));
            Options = options.Clone();

            // Trimmed: a token read from a file or a secrets store often ends in a newline.
            var token = (Options.ApiToken ?? Environment.GetEnvironmentVariable(TrackberryOptions.TokenEnvironmentVariable))?.Trim();
            if (string.IsNullOrEmpty(token))
                throw new ArgumentException($"No API token: pass one, or set {TrackberryOptions.TokenEnvironmentVariable}.", nameof(options));
            if (token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
                throw new ArgumentException("The API token contains spaces or control characters.", nameof(options));
            if (Options.BaseUrl == null || !Options.BaseUrl.IsAbsoluteUri)
                throw new ArgumentException("BaseUrl must be an absolute URL.", nameof(options));
            if (Options.MaxRetries < 0)
                throw new ArgumentException("MaxRetries cannot be negative.", nameof(options));
            if (Options.MaxRetryDelay < TimeSpan.Zero)
                throw new ArgumentException("MaxRetryDelay cannot be negative.", nameof(options));
            if (Options.Timeout <= TimeSpan.Zero && Options.Timeout != System.Threading.Timeout.InfiniteTimeSpan)
                throw new ArgumentException("Timeout must be positive (or Timeout.InfiniteTimeSpan).", nameof(options));

            // Not kept on the public copy: a logged or serialized Options would show it.
            Options.ApiToken = null;

            var operations = new Operations(Options.BaseUrl);
            var ownsHandler = Options.HttpMessageHandler == null;
            var primary = Options.HttpMessageHandler ?? new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = DecompressionMethods.All,
            };
            var retries = new RetryHandler(Options.MaxRetries, Options.MaxRetryDelay, Options.Timeout) { InnerHandler = primary };
            configureRetries?.Invoke(retries);
            var errors = new ErrorHandler { InnerHandler = retries };
            var headers = new RequestHeadersHandler(token, Options.ApiVersion, operations) { InnerHandler = errors };

            // Each try has its own timeout (RetryHandler); the client's would cut the retries short.
            _httpClient = new HttpClient(headers, disposeHandler: ownsHandler)
            {
                BaseAddress = Options.BaseUrl,
                Timeout = System.Threading.Timeout.InfiniteTimeSpan,
            };

            var json = JsonOptions.Provider;
            var tokens = new StaticTokenProvider(new BearerToken(token));

            AlertsAndChecks = new AlertsAndChecksApi(NullLogger<AlertsAndChecksApi>.Instance, _httpClient, json, new AlertsAndChecksApiEvents(), tokens);
            Automations = new AutomationsApi(NullLogger<AutomationsApi>.Instance, _httpClient, json, new AutomationsApiEvents(), tokens);
            BIFeeds = new BIFeedsApi(NullLogger<BIFeedsApi>.Instance, _httpClient, json, new BIFeedsApiEvents(), tokens);
            Companies = new CompaniesApi(NullLogger<CompaniesApi>.Instance, _httpClient, json, new CompaniesApiEvents(), tokens);
            CustomerLinks = new CustomerLinksApi(NullLogger<CustomerLinksApi>.Instance, _httpClient, json, new CustomerLinksApiEvents(), tokens);
            Documents = new DocumentsApi(NullLogger<DocumentsApi>.Instance, _httpClient, json, new DocumentsApiEvents(), tokens);
            ErpForms = new ERPFormsApi(NullLogger<ERPFormsApi>.Instance, _httpClient, json, new ERPFormsApiEvents(), tokens);
            ErpSandbox = new ERPSandboxApi(NullLogger<ERPSandboxApi>.Instance, _httpClient, json, new ERPSandboxApiEvents(), tokens);
            ErpSetups = new ERPSetupsApi(NullLogger<ERPSetupsApi>.Instance, _httpClient, json, new ERPSetupsApiEvents(), tokens);
            Emails = new EmailsApi(NullLogger<EmailsApi>.Instance, _httpClient, json, new EmailsApiEvents(), tokens);
            EmailsAndClaimPacks = new EmailsAndClaimPacksApi(NullLogger<EmailsAndClaimPacksApi>.Instance, _httpClient, json, new EmailsAndClaimPacksApiEvents(), tokens);
            FreeTime = new FreeTimeApi(NullLogger<FreeTimeApi>.Instance, _httpClient, json, new FreeTimeApiEvents(), tokens);
            Labels = new LabelsApi(NullLogger<LabelsApi>.Instance, _httpClient, json, new LabelsApiEvents(), tokens);
            Organization = new OrganizationApi(NullLogger<OrganizationApi>.Instance, _httpClient, json, new OrganizationApiEvents(), tokens);
            PackingLines = new PackingLinesApi(NullLogger<PackingLinesApi>.Instance, _httpClient, json, new PackingLinesApiEvents(), tokens);
            PreAllocations = new PreAllocationsApi(NullLogger<PreAllocationsApi>.Instance, _httpClient, json, new PreAllocationsApiEvents(), tokens);
            ProductsAndOrders = new ProductsAndOrdersApi(NullLogger<ProductsAndOrdersApi>.Instance, _httpClient, json, new ProductsAndOrdersApiEvents(), tokens);
            SavedViews = new SavedViewsApi(NullLogger<SavedViewsApi>.Instance, _httpClient, json, new SavedViewsApiEvents(), tokens);
            ShipmentActions = new ShipmentActionsApi(NullLogger<ShipmentActionsApi>.Instance, _httpClient, json, new ShipmentActionsApiEvents(), tokens);
            ShipmentNotes = new ShipmentNotesApi(NullLogger<ShipmentNotesApi>.Instance, _httpClient, json, new ShipmentNotesApiEvents(), tokens);
            Shipments = new ShipmentsApi(NullLogger<ShipmentsApi>.Instance, _httpClient, json, new ShipmentsApiEvents(), tokens);
            Specification = new SpecificationApi(NullLogger<SpecificationApi>.Instance, _httpClient, json, new SpecificationApiEvents(), tokens);
            Warehouse = new WarehouseApi(NullLogger<WarehouseApi>.Instance, _httpClient, json, new WarehouseApiEvents(), tokens);
            Webhooks = new WebhooksApi(NullLogger<WebhooksApi>.Instance, _httpClient, json, new WebhooksApiEvents(), tokens);
        }

        /// <summary>The options this client was made with (a copy: changing it changes nothing; the token is left out).</summary>
        public TrackberryOptions Options { get; }

        /// <summary>Monitoring alerts and document checks.</summary>
        public IAlertsAndChecksApi AlertsAndChecks { get; }
        /// <summary>Automations and their runs.</summary>
        public IAutomationsApi Automations { get; }
        /// <summary>The flat BI feeds.</summary>
        public IBIFeedsApi BIFeeds { get; }
        /// <summary>Suppliers, forwarders and customers.</summary>
        public ICompaniesApi Companies { get; }
        /// <summary>Customer tracking links.</summary>
        public ICustomerLinksApi CustomerLinks { get; }
        /// <summary>Documents: upload, read, download, file.</summary>
        public IDocumentsApi Documents { get; }
        /// <summary>Pages of an ERP's entry form, read by AI. A person checks the matches before anything is entered.</summary>
        public IERPFormsApi ErpForms { get; }
        /// <summary>An ERP sandbox's simulations.</summary>
        public IERPSandboxApi ErpSandbox { get; }
        /// <summary>How an integration fills in an ERP's screens, shared by the organization's computers, every version kept.</summary>
        public IERPSetupsApi ErpSetups { get; }
        /// <summary>A shipment's emails and the held ones.</summary>
        public IEmailsApi Emails { get; }
        /// <summary>Emails to third parties and claim packs.</summary>
        public IEmailsAndClaimPacksApi EmailsAndClaimPacks { get; }
        /// <summary>Demurrage and detention free time.</summary>
        public IFreeTimeApi FreeTime { get; }
        /// <summary>Labels.</summary>
        public ILabelsApi Labels { get; }
        /// <summary>The token's organization.</summary>
        public IOrganizationApi Organization { get; }
        /// <summary>Packing lines.</summary>
        public IPackingLinesApi PackingLines { get; }
        /// <summary>Boxes set aside for customers.</summary>
        public IPreAllocationsApi PreAllocations { get; }
        /// <summary>Products, purchase orders and expected shipments.</summary>
        public IProductsAndOrdersApi ProductsAndOrders { get; }
        /// <summary>Saved views.</summary>
        public ISavedViewsApi SavedViews { get; }
        /// <summary>Writes on a shipment: labels, archive, ERP confirmation and export, tracking, ...</summary>
        public IShipmentActionsApi ShipmentActions { get; }
        /// <summary>A shipment's notes.</summary>
        public IShipmentNotesApi ShipmentNotes { get; }
        /// <summary>Shipments and what hangs off them, the ERP consignment included.</summary>
        public IShipmentsApi Shipments { get; }
        /// <summary>The OpenAPI document.</summary>
        public ISpecificationApi Specification { get; }
        /// <summary>Warehouses, closures and delivery days.</summary>
        public IWarehouseApi Warehouse { get; }
        /// <summary>Webhook endpoints and deliveries.</summary>
        public IWebhooksApi Webhooks { get; }

        /// <summary>
        /// Whether the token belongs to a sandbox organization (<c>sandbox</c> from
        /// <c>get_organization</c>). Asked once, then remembered.
        /// </summary>
        public async Task<bool> IsSandboxAsync(CancellationToken cancellationToken = default)
        {
            var known = Volatile.Read(ref _sandbox);
            if (known != 0)
                return known == 2;
            var response = await Organization.GetOrganizationAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            var organization = response.Ok() ?? throw new InvalidOperationException($"get_organization answered {(int)response.StatusCode} with no organization.");
            Volatile.Write(ref _sandbox, organization.Sandbox ? 2 : 1);
            return organization.Sandbox;
        }

        /// <inheritdoc />
        public void Dispose() => _httpClient.Dispose();

        private static string ReadSdkVersion()
        {
            var assembly = typeof(TrackberryClient).Assembly;
            var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version?.ToString()
                ?? "0.0.0";
            var plus = version.IndexOf('+');
            return plus < 0 ? version : version.Substring(0, plus);
        }
    }

    /// <summary>Hands the generated clients the one token, at once (the generated default rate-limits tokens on a timer).</summary>
    internal sealed class StaticTokenProvider : TokenProvider<BearerToken>
    {
        private readonly BearerToken _token;

        internal StaticTokenProvider(BearerToken token) => _token = token;

        protected internal override ValueTask<BearerToken> GetAsync(string header = "", CancellationToken cancellation = default) =>
            new ValueTask<BearerToken>(_token);
    }

    /// <summary>The generated models' JSON settings, built once.</summary>
    internal static class JsonOptions
    {
        private static readonly Lazy<JsonSerializerOptionsProvider> Instance = new Lazy<JsonSerializerOptionsProvider>(() =>
        {
            var services = new ServiceCollection();
            // Registers the provider with every model's converter. The generated converters write a single enum
            // through its ToJsonValue method, but a list of enums (a company's roles, a product's
            // wildcard_attributes, a warehouse's open days) through JsonSerializer, where the generated
            // JsonStringEnumConverter writes "Customer" and cannot read "pack_format". Every such wire value is
            // the member name in snake_case, so a snake_case converter ahead of it fixes both directions.
            new HostConfiguration(services).ConfigureJsonOptions(options =>
                options.Converters.Insert(0, new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.SnakeCaseLower)));
            return (JsonSerializerOptionsProvider)services
                .First(service => service.ServiceType == typeof(JsonSerializerOptionsProvider))
                .ImplementationInstance!;
        });

        internal static JsonSerializerOptionsProvider Provider => Instance.Value;
    }
}
