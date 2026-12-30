using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Trackberry.Api;
using Trackberry.Client;
using Trackberry.Model;

namespace Trackberry
{
    /// <summary>
    /// <c>ListAllAsync</c>: every item of a paged list, page after page. Give it the call for one
    /// page, passing the cursor and the cancellation token it hands you as <c>startingAfter</c>
    /// and <c>cancellationToken</c>:
    /// <code>
    /// await foreach (var shipment in trackberry.ListAllAsync((after, ct) =>
    ///     trackberry.Shipments.ListShipmentsAsync(erpStatus: new List&lt;string&gt; { "ready" }, limit: 100, startingAfter: after, cancellationToken: ct)))
    /// </code>
    /// The token is the one given to <c>ListAllAsync</c> (or <c>WithCancellation</c>), so cancelling
    /// stops a page that is being fetched too.
    /// It passes the last item's id (a tariff's <c>key</c>) as <c>starting_after</c> while
    /// <c>has_more</c> is true. One overload per paged operation; the compiler picks it from the
    /// call you write.
    /// </summary>
    public sealed partial class TrackberryClient
    {
        /// <summary>Every item of <c>list_shipments</c>.</summary>
        public IAsyncEnumerable<Shipment> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListShipmentsApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_pending_shipments</c>.</summary>
        public IAsyncEnumerable<PendingShipment> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListPendingShipmentsApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_shipment_messages</c>.</summary>
        public IAsyncEnumerable<ShipmentMessage> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListShipmentMessagesApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_shipment_share_links</c>.</summary>
        public IAsyncEnumerable<ShareLink> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListShipmentShareLinksApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_erp_import_reports</c>.</summary>
        public IAsyncEnumerable<ErpImportReport> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListErpImportReportsApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_companies</c>.</summary>
        public IAsyncEnumerable<Company> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListCompaniesApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_alerts</c>.</summary>
        public IAsyncEnumerable<MonitoringAlert> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListAlertsApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_checks</c>.</summary>
        public IAsyncEnumerable<ShipmentCheck> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListChecksApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_warehouses</c>.</summary>
        public IAsyncEnumerable<Warehouse> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListWarehousesApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_warehouse_closures</c>.</summary>
        public IAsyncEnumerable<WarehouseClosure> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListWarehouseClosuresApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_labels</c>.</summary>
        public IAsyncEnumerable<Label> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListLabelsApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_automation_runs</c>.</summary>
        public IAsyncEnumerable<AutomationRun> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListAutomationRunsApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_carrier_free_times</c>.</summary>
        public IAsyncEnumerable<CarrierFreeTime> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListCarrierFreeTimesApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_free_time_rules</c>.</summary>
        public IAsyncEnumerable<FreeTimeRule> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListFreeTimeRulesApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_free_time_tariffs</c> (paged by <c>key</c>).</summary>
        public IAsyncEnumerable<FreeTimeTariff> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListFreeTimeTariffsApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Key, cancellationToken);

        /// <summary>Every item of <c>list_held_emails</c>.</summary>
        public IAsyncEnumerable<HeldEmail> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListHeldEmailsApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_products</c>.</summary>
        public IAsyncEnumerable<Product> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListProductsApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_purchase_orders</c>.</summary>
        public IAsyncEnumerable<PurchaseOrder> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListPurchaseOrdersApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_expected_shipments</c>.</summary>
        public IAsyncEnumerable<ExpectedShipment> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListExpectedShipmentsApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_erp_entries</c>.</summary>
        public IAsyncEnumerable<ErpEntrySummary> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListErpEntriesApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_erp_setups</c>, each without its content.</summary>
        public IAsyncEnumerable<ErpSetupSummary> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListErpSetupsApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        /// <summary>Every item of <c>list_webhook_deliveries</c>.</summary>
        public IAsyncEnumerable<WebhookDelivery> ListAllAsync(Func<Option<string>, CancellationToken, Task<IListWebhookDeliveriesApiResponse>> fetchPage, CancellationToken cancellationToken = default) =>
            Paginate(fetchPage, response => response.Ok(), page => page.Data, page => page.HasMore, item => item.Id, cancellationToken);

        internal static async IAsyncEnumerable<TItem> Paginate<TResponse, TPage, TItem>(
            Func<Option<string>, CancellationToken, Task<TResponse>> fetchPage,
            Func<TResponse, TPage?> page,
            Func<TPage, IEnumerable<TItem>?> items,
            Func<TPage, bool> hasMore,
            Func<TItem, string?> cursor,
            [EnumeratorCancellation] CancellationToken cancellationToken)
            where TResponse : IApiResponse
            where TPage : class
        {
            if (fetchPage == null)
                throw new ArgumentNullException(nameof(fetchPage));

            Option<string> startingAfter = default;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var response = await fetchPage(startingAfter, cancellationToken).ConfigureAwait(false);
                var current = page(response)
                    ?? throw new InvalidOperationException($"A list answered {(int)response.StatusCode} with no page.");

                string? last = null;
                foreach (var item in items(current) ?? (IEnumerable<TItem>)Array.Empty<TItem>())
                {
                    last = cursor(item);
                    yield return item;
                }

                if (!hasMore(current))
                    yield break;
                if (string.IsNullOrEmpty(last))
                    throw new InvalidOperationException("A list said has_more with no item to continue after.");
                if (!seen.Add(last!))
                    throw new InvalidOperationException($"A list ended a page on {last} again; stopping rather than looping.");
                startingAfter = new Option<string>(last);
            }
        }
    }
}
