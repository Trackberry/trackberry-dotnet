/*
 * Trackberry API
 *
 * The Trackberry API gives a customer's own scripts, BI tools, ERPs and coding agents access to the shipments of one organization: shipment details, containers, tracking events, ETA history, demurrage and detention clocks, open monitoring alerts, document checks, documents, the data extracted from documents, and packing lists with pallets and lines.  It is **mostly read-only**: most endpoints are a `GET`. The writes include creating and revoking a customer's tracking link (`create_shipment_share_link`, `revoke_share_link`), uploading a document for extraction (`upload_document`), filing, moving, replacing, restoring, recategorizing, reparsing and deleting a document (`set_document_relevance`, `move_document`, `replace_document`, `restore_document`, `recategorize_document`, `reparse_document`, `delete_document`), pre-allocating boxes to a customer (`create_packing_line_preallocation`, `update_preallocation`, `delete_preallocation`), writing a shipment's notes (`append_shipment_note`, `replace_shipment_notes`), correcting a shipment's low-risk fields (`update_shipment`) and adding or removing warehouse closures (`create_warehouse_closure`, `delete_warehouse_closure`), among others. Every endpoint that is not a `GET` is a write and needs a token with the `write` scope (a 403 `insufficient_scope` otherwise), an ERP sandbox's `simulate_shipment_event` included. It sends no CORS headers (it is for servers and scripts, not browsers). To be called when something changes instead of polling, set up signed webhooks: the events and their payloads are under `webhooks` below, and the guide is at /learn/docs/guides/webhooks.  ## When to use which endpoint  - Find shipments: `list_shipments` (filter by text, status, label, archived flag, creation time or ETA). - Everything about one shipment: `get_shipment`, then `get_shipment_timeline` for tracking events and ETA   revisions, `get_shipment_map` for the route, vessel position and track to draw on a map, `get_shipment_free_time` for demurrage and detention, `list_shipment_documents` and   `list_shipment_packing_lists` for paperwork. - One document: `get_document` for its details, `get_document_data` for the data extracted from it and   `download_document_file` to download the file itself. - Turn a loading sheet, packing list, invoice or bill of lading into data, tracked or not: `upload_document`,   then `get_document_data` once `get_document` says `data_available` is true (or wait for the `document.processed` webhook). - Suppliers, forwarders and customers: `list_companies` (search by name or any spelling) and `get_company`;   pass a company id as `supplier`, `forwarder` or `customer` to `list_shipments`. - What needs attention now: `list_alerts` (open monitoring alerts), `list_checks` (failed and warning   document checks) and `list_free_time_at_risk` (containers close to or past their free time). - Give one of your customers a tracking link for a shipment: `create_shipment_share_link` (send the   customer's own order number as `customer_reference`; asking again for the same one returns the same   link). List a shipment's links with `list_shipment_share_links`, read one with `get_share_link` and   switch one off with `revoke_share_link`. - Set boxes aside for a customer: `list_shipment_preallocations` to see what is taken (and   `preallocated_boxes` on each line of `list_shipment_packing_lists` to see what is free), then   `create_packing_line_preallocation`, `update_preallocation` and `delete_preallocation`. - Correct a shipment's reference, ERP reference, consignor, delivery place, dates, load type or forwarder details:   `update_shipment`; the answer lists what changed. - Tell Trackberry the warehouse is shut (or open against its calendar): `create_warehouse_closure`, undone   with `delete_warehouse_closure`; read them with `list_warehouse_closures`. - Leave a note on a shipment: `append_shipment_note` adds a paragraph and never overwrites a colleague's   text; `replace_shipment_notes` replaces the whole text. - Share how an integration fills an ERP's screens between an organization's computers: `list_erp_setups`,   `get_erp_setup`, `create_erp_setup` and `update_erp_setup`, every version kept. - Which organization and API version a token is bound to: `get_organization`. - Load data into Power BI, Excel or another BI tool: `list_feed_shipments`, `list_feed_events` and   `list_feed_kpis` return whole flat tables (see \"BI feeds\" below).  ## Authentication  Send a token in the `Authorization` header: `Authorization: Bearer tb_...`. A token is `tb_` followed by 40 letters and digits. A member of the organization creates it under Settings, API & webhooks, and it is shown once. A token belongs to one user and one organization and can read what that user can read in that organization. A token has the `read` scope, or `read` and `write`; `write` is chosen at creation and lets it call every endpoint that is not a `GET` (the writes, an ERP sandbox's simulations included), and only while its owner is not a read-only member. It expires after 30 days, 90 days, 1 year or never (chosen at creation), stops working when revoked, and stops working when the user leaves the organization. The organization is implied by the token: there is no organization slug in any URL. The only endpoint that needs no token is `get_openapi_document`.  ## Versioning  The API is versioned. A version is named after its release day, for example `2026-10-01`, and this document describes the latest one (`info.version`). An organization is pinned to the latest version on its first request that has no `Trackberry-Version` header, and every later response has that shape until an organization admin moves the pin forward in settings. To try another published version, send `Trackberry-Version: <version>` on a request: it applies to that request only and does not change the pin. An unknown version is a 400 with code `invalid_version`. Responses carry a `Trackberry-Version` header with the version they were built for.  Additive changes never create a new version: new endpoints, new fields, new optional parameters and new values in a documented enum are added to every version. **Clients must ignore unknown fields** (every object here sets `additionalProperties: true`) and should not fail on an enum value they do not know. Removing or renaming a field, changing a type, unit or meaning, or changing a default filter is a breaking change and only ever ships as a new version.  ## IDs  Object ids are strings shaped `<prefix>_<integer>`, for example `shp_812`. The prefix names the kind of object: `org` organization, `tok` API token, `shp` shipment, `ctr` container, `lbl` label, `leg` shipment leg, `evt` tracking event, `eta` ETA revision, `alr` monitoring alert, `chk` shipment check, `doc` document, `pkl` packing list, `plt` pallet, `pln` packing line, `shl` customer link, `pre` pre-allocation, `whs` warehouse, `wcl` warehouse closure. Treat ids as opaque and pass them back exactly as received. An id with the wrong prefix or from another organization in a path is a 404; a malformed id given as a query parameter is a 400.  ## Lists and paging  List endpoints return `{ \"object\": \"list\", \"data\": [...], \"has_more\": boolean }`. Lists that can grow (`list_shipments`, `list_alerts`, `list_checks`, `list_companies`, `list_shipment_share_links`) are ordered by id, newest first, and use keyset paging: `limit` (1 to 100, default 25) and `starting_after`, the `id` of the last item of the previous page. Keep paging while `has_more` is true. Items that arrive while you page cause no gaps and no repeats. Lists bounded by one shipment or one population (documents, packing lists, free time at risk) are not paged and always have `has_more: false`. Filters that take several values take them as one comma-separated value, for example `status=in_transit,arrived`.  ## Formats  Timestamps are UTC ISO 8601 with a `Z` suffix (`2026-09-29T14:03:00Z`); the only exception is `occurred_at_local`, which keeps the local offset of the place the event happened. Calendar days are `YYYY-MM-DD`. Query parameters that take a time accept either a full date-time or a bare date (midnight UTC). Weights are kilograms, temperatures are degrees Celsius, statuses are lowercase snake_case strings. A field with no value is always present and `null`, never omitted; empty lists are `[]`. A path may end in `.json`; any other extension is a 404, except on the three BI feeds, which also take `.csv`. Unknown query parameters are ignored.  ## BI feeds  `list_feed_shipments`, `list_feed_events` and `list_feed_kpis` (paths under `/feed`) return a whole table in one response instead of a paged list, as CSV (`.csv`) or JSON (`.json`, the default). They use the same Bearer token, so Power BI's Web connector can call them with an `Authorization` header and refresh on a schedule. Column names are `snake_case` and stable; new columns are only ever added at the end. In JSON the body is `{ \"object\": \"feed\", \"name\", \"columns\", \"data\" }`, `data` being one flat object per row. In CSV the first line is the header. Dates are ISO 8601; empty cells are `null` in JSON. The response is streamed, so large organizations are fine. A CSV cell that would run as a formula in a spreadsheet (it starts with `=`, `+`, `-` or `@`, the full-width forms included) is written with a leading apostrophe, and line breaks inside a cell become spaces. CSV starts with a UTF-8 byte order mark. Prefer JSON for Power BI: numbers arrive typed and no locale can misread a decimal point. The token goes in the header only: a token in a URL would end up in logs and browser history.  Feeds are heavy, so each organization runs one at a time (a second request while one is running is a 429 with code `feed_in_progress` and a `Retry-After` header) and a token may request at most 6 feeds a minute. A failure while a feed is streaming ends the connection abnormally, which a client sees as an error and not as a short table. Power BI ignores columns added later until its query is edited.  ## Errors  Every error has the same body, `{ \"error\": { \"type\", \"code\", \"message\", \"param\" } }`, with `param` naming the offending parameter or header when there is one and `null` otherwise. Branch on `code`, show `message` to people. Requests with a body send it as JSON with `Content-Type: application/json` (`create_shipment_share_link`, `create_packing_line_preallocation`, `update_preallocation`, `append_shipment_note`, `replace_shipment_notes`, `update_shipment`, `create_warehouse_closure`, `set_document_relevance`, `move_document`, `recategorize_document`, `create_erp_setup`, `update_erp_setup`), except `upload_document`, `replace_document`, `create_erp_form_reading` and `add_erp_entry_picture`, which are `multipart/form-data`.  ## Retrying writes  Every request that is not a `GET` takes an optional `Idempotency-Key` header: a key you generate, such as a UUID. Retry a write that timed out with the same key and the same request, and you get the first response again, marked `Idempotent-Replayed: true`, instead of doing the write twice. Keys last 24 hours and belong to the token. The same key with a different request is a 400 (`idempotency_key_reused`), and a retry while the first request is still running is a 409 (`idempotency_key_in_progress`). `track_shipment` (where the key is required), `upload_document` and `simulate_shipment_event` keep their own handling of the key, shared by the organization's tokens and without the `Idempotent-Replayed` header: their descriptions say how. So do `send_webhook_test_event` and `redeliver_webhook_delivery`, whose key is kept on the delivery it made, per endpoint, for as long as the delivery (30 days). A replayed request still counts toward the rate limits.  ## Rate limits  600 requests per 5 minutes per token, 1,200 per 5 minutes per IP address across all tokens, and 30 per 5 minutes per IP address for requests that carry no token (this includes `get_openapi_document`), and 120 uploads (`upload_document`, `replace_document`) an hour per token, and 10 re-readings (`recategorize_document`, `reparse_document`) an hour per token, and 30 ERP form pages (`create_erp_form_reading`) an hour per token, and 60 ERP setup writes (`create_erp_setup`, `update_erp_setup`) an hour per token. Past a limit the response is a 429 with a `Retry-After` header giving the seconds to wait.  ## Support  Email support@trackberry.com with what you are building if a missing capability blocks you. 
 *
 * The version of the OpenAPI document: 2026-10-01
 * Contact: support@trackberry.com
 * Generated by: https://github.com/openapitools/openapi-generator.git
 */

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Trackberry.Api;
using Trackberry.Model;

namespace Trackberry.Client
{
    /// <summary>
    /// Provides hosting configuration for Trackberry
    /// </summary>
    public partial class HostConfiguration
    {
        private readonly IServiceCollection _services;
        private readonly JsonSerializerOptions _jsonOptions = new JsonSerializerOptions();

        internal bool HttpClientsAdded { get; private set; }

        /// <summary>
        /// Instantiates the class 
        /// </summary>
        /// <param name="services"></param>
        public HostConfiguration(IServiceCollection services)
        {
            _services = services;
            _jsonOptions.Converters.Add(new JsonStringEnumConverter());
            _jsonOptions.Converters.Add(new AcknowledgeCheckRequestJsonConverter());
            _jsonOptions.Converters.Add(new AddCompanyAliasRequestJsonConverter());
            _jsonOptions.Converters.Add(new AddProductSupplierReferenceRequestJsonConverter());
            _jsonOptions.Converters.Add(new AddProductSupplierReferenceRequestConversionFactorJsonConverter());
            _jsonOptions.Converters.Add(new AddShipmentLabelRequestJsonConverter());
            _jsonOptions.Converters.Add(new AlertCreatedRequestJsonConverter());
            _jsonOptions.Converters.Add(new AlertCreatedRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new AppendShipmentNoteRequestJsonConverter());
            _jsonOptions.Converters.Add(new AutomationJsonConverter());
            _jsonOptions.Converters.Add(new AutomationActionsInnerJsonConverter());
            _jsonOptions.Converters.Add(new AutomationBackfillJsonConverter());
            _jsonOptions.Converters.Add(new AutomationConditionsInnerJsonConverter());
            _jsonOptions.Converters.Add(new AutomationListJsonConverter());
            _jsonOptions.Converters.Add(new AutomationRunJsonConverter());
            _jsonOptions.Converters.Add(new AutomationRunListJsonConverter());
            _jsonOptions.Converters.Add(new CarrierFreeTimeJsonConverter());
            _jsonOptions.Converters.Add(new CarrierFreeTimeListJsonConverter());
            _jsonOptions.Converters.Add(new CfsReleaseJsonConverter());
            _jsonOptions.Converters.Add(new ChangeShipmentTransportReference200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new ChangeShipmentTransportReferenceRequestJsonConverter());
            _jsonOptions.Converters.Add(new CheckAcknowledgementJsonConverter());
            _jsonOptions.Converters.Add(new CheckRunJsonConverter());
            _jsonOptions.Converters.Add(new ClaimNoticeJsonConverter());
            _jsonOptions.Converters.Add(new ClaimNoticeDetailJsonConverter());
            _jsonOptions.Converters.Add(new ClaimNoticeListJsonConverter());
            _jsonOptions.Converters.Add(new ClaimPackJsonConverter());
            _jsonOptions.Converters.Add(new CompanyJsonConverter());
            _jsonOptions.Converters.Add(new CompanyErpCodeJsonConverter());
            _jsonOptions.Converters.Add(new CompanyListJsonConverter());
            _jsonOptions.Converters.Add(new CompanyOpenShipmentsJsonConverter());
            _jsonOptions.Converters.Add(new CompanyReferenceJsonConverter());
            _jsonOptions.Converters.Add(new ContainerJsonConverter());
            _jsonOptions.Converters.Add(new CreateCompanyRequestJsonConverter());
            _jsonOptions.Converters.Add(new CreateCompanyRequestErpCodesInnerJsonConverter());
            _jsonOptions.Converters.Add(new CreateErpSetupRequestJsonConverter());
            _jsonOptions.Converters.Add(new CreateExpectedShipmentsRequestJsonConverter());
            _jsonOptions.Converters.Add(new CreateExpectedShipmentsRequestPhasesInnerJsonConverter());
            _jsonOptions.Converters.Add(new CreateExpectedShipmentsRequestUnitPriceJsonConverter());
            _jsonOptions.Converters.Add(new CreatePackingLinePreallocationRequestJsonConverter());
            _jsonOptions.Converters.Add(new CreatePackingLinePreallocationRequestUnitPriceJsonConverter());
            _jsonOptions.Converters.Add(new CreateProductRequestJsonConverter());
            _jsonOptions.Converters.Add(new CreateProductRequestErpArticleNumberJsonConverter());
            _jsonOptions.Converters.Add(new CreateProductRequestErpSubArticleNumberJsonConverter());
            _jsonOptions.Converters.Add(new CreateShipmentShareLinkRequestJsonConverter());
            _jsonOptions.Converters.Add(new CreateWarehouseClosureRequestJsonConverter());
            _jsonOptions.Converters.Add(new DeleteDocument200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new DismissHeldEmail200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new DocumentJsonConverter());
            _jsonOptions.Converters.Add(new DocumentDataJsonConverter());
            _jsonOptions.Converters.Add(new DocumentListJsonConverter());
            _jsonOptions.Converters.Add(new DocumentProcessedRequestJsonConverter());
            _jsonOptions.Converters.Add(new DocumentProcessedRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new EmailAnalysisJsonConverter());
            _jsonOptions.Converters.Add(new EmailPreviewJsonConverter());
            _jsonOptions.Converters.Add(new EmailReceiptJsonConverter());
            _jsonOptions.Converters.Add(new EmailSuggestionJsonConverter());
            _jsonOptions.Converters.Add(new ErpConfirmationJsonConverter());
            _jsonOptions.Converters.Add(new ErpConsignmentJsonConverter());
            _jsonOptions.Converters.Add(new ErpConsignmentChangesSinceExportInnerJsonConverter());
            _jsonOptions.Converters.Add(new ErpConsignmentChangesSinceExportInnerAfterJsonConverter());
            _jsonOptions.Converters.Add(new ErpConsignmentChangesSinceExportInnerBeforeJsonConverter());
            _jsonOptions.Converters.Add(new ErpConsignmentGroupJsonConverter());
            _jsonOptions.Converters.Add(new ErpConsignmentLineJsonConverter());
            _jsonOptions.Converters.Add(new ErpConsignmentLinesInnerJsonConverter());
            _jsonOptions.Converters.Add(new ErpConsignmentSupplierInvoicesInnerJsonConverter());
            _jsonOptions.Converters.Add(new ErpConsignmentWarningsInnerJsonConverter());
            _jsonOptions.Converters.Add(new ErpEntryJsonConverter());
            _jsonOptions.Converters.Add(new ErpEntryChecksInnerJsonConverter());
            _jsonOptions.Converters.Add(new ErpEntryCountsJsonConverter());
            _jsonOptions.Converters.Add(new ErpEntryListJsonConverter());
            _jsonOptions.Converters.Add(new ErpEntryPictureJsonConverter());
            _jsonOptions.Converters.Add(new ErpEntrySummaryJsonConverter());
            _jsonOptions.Converters.Add(new ErpExportJsonConverter());
            _jsonOptions.Converters.Add(new ErpFormMatchJsonConverter());
            _jsonOptions.Converters.Add(new ErpFormReadingJsonConverter());
            _jsonOptions.Converters.Add(new ErpImportErrorJsonConverter());
            _jsonOptions.Converters.Add(new ErpImportReportJsonConverter());
            _jsonOptions.Converters.Add(new ErpImportReportListJsonConverter());
            _jsonOptions.Converters.Add(new ErpImportRetryJsonConverter());
            _jsonOptions.Converters.Add(new ErpReservationJsonConverter());
            _jsonOptions.Converters.Add(new ErpSetupJsonConverter());
            _jsonOptions.Converters.Add(new ErpSetupListJsonConverter());
            _jsonOptions.Converters.Add(new ErpSetupSummaryJsonConverter());
            _jsonOptions.Converters.Add(new ErrorJsonConverter());
            _jsonOptions.Converters.Add(new ErrorErrorJsonConverter());
            _jsonOptions.Converters.Add(new EtaRevisionJsonConverter());
            _jsonOptions.Converters.Add(new EventFeedRowJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedCostsJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedCostsContainersInnerJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedCostsContainersInnerFlagsInnerJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedCostsContainersInnerIncludedInnerJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedCostsContainersInnerLinesInnerJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedCostsContainersInnerLinesInnerFreePeriodJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedCostsContainersInnerLinesInnerNextChangeJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedCostsContainersInnerLinesInnerOriginJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedCostsContainersInnerNotCoveredInnerJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedShipmentJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedShipmentDocumentsInnerJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedShipmentListJsonConverter());
            _jsonOptions.Converters.Add(new ExpectedShipmentSuggestionsInnerJsonConverter());
            _jsonOptions.Converters.Add(new FieldChangeJsonConverter());
            _jsonOptions.Converters.Add(new FieldChangeFromJsonConverter());
            _jsonOptions.Converters.Add(new FieldChangeToJsonConverter());
            _jsonOptions.Converters.Add(new FollowShipmentVesselRequestJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeBucketJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeBucketTiersInnerJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeClockJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeRuleJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeRuleListJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeSummaryJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeSummaryCollectBySkippedInnerJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeSummaryDaysOffJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeSummaryDaysOffDaysInnerJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeSummaryDaysOffWaitingCostJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeSummaryEmptyReturnJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeSummaryListJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeTariffJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeTariffIncludedInnerJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeTariffListJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeTariffNotCoveredInnerJsonConverter());
            _jsonOptions.Converters.Add(new FreeTimeTariffRulesInnerJsonConverter());
            _jsonOptions.Converters.Add(new GoodsReceiptApplicationJsonConverter());
            _jsonOptions.Converters.Add(new HeldEmailJsonConverter());
            _jsonOptions.Converters.Add(new HeldEmailAuthenticationJsonConverter());
            _jsonOptions.Converters.Add(new HeldEmailListJsonConverter());
            _jsonOptions.Converters.Add(new InspectionReportJsonConverter());
            _jsonOptions.Converters.Add(new InspectionReportListJsonConverter());
            _jsonOptions.Converters.Add(new InspectionResultJsonConverter());
            _jsonOptions.Converters.Add(new KpiFeedRowJsonConverter());
            _jsonOptions.Converters.Add(new LabelJsonConverter());
            _jsonOptions.Converters.Add(new LabelListJsonConverter());
            _jsonOptions.Converters.Add(new ListFeedEvents200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new ListFeedKpis200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new ListFeedShipments200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new MapPackingLineArticleRequestJsonConverter());
            _jsonOptions.Converters.Add(new MapPointJsonConverter());
            _jsonOptions.Converters.Add(new MarkShipmentArrivedRequestJsonConverter());
            _jsonOptions.Converters.Add(new MatchExpectedShipmentRequestJsonConverter());
            _jsonOptions.Converters.Add(new MonitoringAlertJsonConverter());
            _jsonOptions.Converters.Add(new MonitoringAlertListJsonConverter());
            _jsonOptions.Converters.Add(new MoveDocumentRequestJsonConverter());
            _jsonOptions.Converters.Add(new OrganizationJsonConverter());
            _jsonOptions.Converters.Add(new OrganizationTokenJsonConverter());
            _jsonOptions.Converters.Add(new PackingLineJsonConverter());
            _jsonOptions.Converters.Add(new PackingLineValuesJsonConverter());
            _jsonOptions.Converters.Add(new PackingListJsonConverter());
            _jsonOptions.Converters.Add(new PackingListListJsonConverter());
            _jsonOptions.Converters.Add(new PackingListTotalsJsonConverter());
            _jsonOptions.Converters.Add(new PalletJsonConverter());
            _jsonOptions.Converters.Add(new PendingShipmentJsonConverter());
            _jsonOptions.Converters.Add(new PendingShipmentDocumentsInnerJsonConverter());
            _jsonOptions.Converters.Add(new PendingShipmentListJsonConverter());
            _jsonOptions.Converters.Add(new PlaceJsonConverter());
            _jsonOptions.Converters.Add(new PreallocationJsonConverter());
            _jsonOptions.Converters.Add(new PreallocationAutomationJsonConverter());
            _jsonOptions.Converters.Add(new PreallocationListJsonConverter());
            _jsonOptions.Converters.Add(new ProductJsonConverter());
            _jsonOptions.Converters.Add(new ProductListJsonConverter());
            _jsonOptions.Converters.Add(new ProductSupplierDescriptionsInnerJsonConverter());
            _jsonOptions.Converters.Add(new ProductSupplierReferencesInnerJsonConverter());
            _jsonOptions.Converters.Add(new PurchaseOrderJsonConverter());
            _jsonOptions.Converters.Add(new PurchaseOrderLinesInnerJsonConverter());
            _jsonOptions.Converters.Add(new PurchaseOrderListJsonConverter());
            _jsonOptions.Converters.Add(new PurchaseOrderSupplierJsonConverter());
            _jsonOptions.Converters.Add(new RecategorizeDocumentRequestJsonConverter());
            _jsonOptions.Converters.Add(new RecordCfsReleaseRequestJsonConverter());
            _jsonOptions.Converters.Add(new RecordErpEntryRequestJsonConverter());
            _jsonOptions.Converters.Add(new RecordErpEntryRequestChecksInnerJsonConverter());
            _jsonOptions.Converters.Add(new RecordErpExportRequestJsonConverter());
            _jsonOptions.Converters.Add(new ReleaseHeldEmail200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new ReplaceDocument201ResponseJsonConverter());
            _jsonOptions.Converters.Add(new ReplaceShipmentNotesRequestJsonConverter());
            _jsonOptions.Converters.Add(new ReportErpImportFailedRequestJsonConverter());
            _jsonOptions.Converters.Add(new ReportErpImportFailedRequestErrorsInnerJsonConverter());
            _jsonOptions.Converters.Add(new RequestDocumentCorrectionRequestJsonConverter());
            _jsonOptions.Converters.Add(new RequestSupplierDocumentRequestJsonConverter());
            _jsonOptions.Converters.Add(new RequestSupplierDocumentsRequestJsonConverter());
            _jsonOptions.Converters.Add(new ReserveShipmentForErpRequestJsonConverter());
            _jsonOptions.Converters.Add(new RunAutomationOnExistingRequestJsonConverter());
            _jsonOptions.Converters.Add(new SandboxChecklistJsonConverter());
            _jsonOptions.Converters.Add(new SandboxChecklistProductionStepsInnerJsonConverter());
            _jsonOptions.Converters.Add(new SandboxChecklistSandboxStepsInnerJsonConverter());
            _jsonOptions.Converters.Add(new SandboxSimulationJsonConverter());
            _jsonOptions.Converters.Add(new SandboxSimulationChangesInnerJsonConverter());
            _jsonOptions.Converters.Add(new SavedViewJsonConverter());
            _jsonOptions.Converters.Add(new SavedViewListJsonConverter());
            _jsonOptions.Converters.Add(new SendClaimNotice200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new SendClaimNoticeRequestJsonConverter());
            _jsonOptions.Converters.Add(new SendWebhookTestEventRequestJsonConverter());
            _jsonOptions.Converters.Add(new SetDocumentRelevanceRequestJsonConverter());
            _jsonOptions.Converters.Add(new SetPackingLineValuesRequestJsonConverter());
            _jsonOptions.Converters.Add(new SetShipmentGgnRequestJsonConverter());
            _jsonOptions.Converters.Add(new ShareLinkJsonConverter());
            _jsonOptions.Converters.Add(new ShareLinkAutomationJsonConverter());
            _jsonOptions.Converters.Add(new ShareLinkListJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentCargoJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentCarrierJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentCheckJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentCheckListJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentChecksJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentChecksCompletedRequestJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentChecksCompletedRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentChecksCompletedRequestDataChecksJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentChecksCompletedRequestDataChecksResultsInnerJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentCompanyJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentConfirmationRevokedRequestJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentConfirmationRevokedRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentConfirmationRevokedRequestDataErpJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentConfirmationRevokedRequestDataErpConsignmentJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentConfirmedRequestJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentConfirmedRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentConfirmedRequestDataErpJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentConfirmedRequestDataErpConsignmentJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentConfirmedRequestDataErpConsignmentLinesInnerJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentCustomsHoldReleasedRequestJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentCustomsHoldReleasedRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentCustomsHoldReleasedRequestDataCustomsHoldJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentCustomsHoldRequestJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentCustomsHoldRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentCustomsHoldRequestDataCustomsHoldJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentDeliveryPlaceJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentErpChangedSinceExportRequestJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentErpChangedSinceExportRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentErpChangedSinceExportRequestDataErpJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentErpImportFailedRequestJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentErpImportFailedRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentErpReadyRequestJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentErpReadyRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentErpReadyRequestDataErpJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentEtaChangedRequestJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentEtaChangedRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentEtaChangedRequestDataPreviousAttributesJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentFeedRowJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentGgnJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentLabelsJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentLegJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentListJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentMapJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentMapDataJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentMapDataPositionTrailInnerJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentMapDataRouteSegmentsInnerJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentMessageJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentMessageListJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentNotesJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentPartiesJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentStatusChangedRequestJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentStatusChangedRequestDataJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentStatusChangedRequestDataPreviousAttributesJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentSupplierJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentTrackingJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentUpdateJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentUpdateChangesValueJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentWarehouseJsonConverter());
            _jsonOptions.Converters.Add(new ShipmentWarehouseAutomationJsonConverter());
            _jsonOptions.Converters.Add(new SimulateShipmentEventRequestJsonConverter());
            _jsonOptions.Converters.Add(new SnoozeAlertRequestJsonConverter());
            _jsonOptions.Converters.Add(new StartShipmentTracking200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new TimelineJsonConverter());
            _jsonOptions.Converters.Add(new TrackShipment200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new TrackShipmentRequestJsonConverter());
            _jsonOptions.Converters.Add(new TrackingEventJsonConverter());
            _jsonOptions.Converters.Add(new TrackingEventLocationJsonConverter());
            _jsonOptions.Converters.Add(new TrackingEventPositionJsonConverter());
            _jsonOptions.Converters.Add(new TrackingEventVesselJsonConverter());
            _jsonOptions.Converters.Add(new TrackingRefreshJsonConverter());
            _jsonOptions.Converters.Add(new UpdateCompanyRequestJsonConverter());
            _jsonOptions.Converters.Add(new UpdateCompanyRequestErpCodesInnerJsonConverter());
            _jsonOptions.Converters.Add(new UpdateErpSetupRequestJsonConverter());
            _jsonOptions.Converters.Add(new UpdateExpectedShipmentRequestJsonConverter());
            _jsonOptions.Converters.Add(new UpdateExpectedShipmentRequestUnitPriceJsonConverter());
            _jsonOptions.Converters.Add(new UpdatePackingLine200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new UpdatePackingLineRequestJsonConverter());
            _jsonOptions.Converters.Add(new UpdatePreallocationRequestJsonConverter());
            _jsonOptions.Converters.Add(new UpdatePreallocationRequestUnitPriceJsonConverter());
            _jsonOptions.Converters.Add(new UpdateProductRequestJsonConverter());
            _jsonOptions.Converters.Add(new UpdateProductRequestErpArticleNumberJsonConverter());
            _jsonOptions.Converters.Add(new UpdateProductRequestErpSubArticleNumberJsonConverter());
            _jsonOptions.Converters.Add(new UpdateShipmentFreeTime200ResponseJsonConverter());
            _jsonOptions.Converters.Add(new UpdateShipmentFreeTimeRequestJsonConverter());
            _jsonOptions.Converters.Add(new UpdateShipmentRequestJsonConverter());
            _jsonOptions.Converters.Add(new VesselTrackingJsonConverter());
            _jsonOptions.Converters.Add(new VesselTrackingCandidatesInnerJsonConverter());
            _jsonOptions.Converters.Add(new WarehouseJsonConverter());
            _jsonOptions.Converters.Add(new WarehouseClosureJsonConverter());
            _jsonOptions.Converters.Add(new WarehouseClosureListJsonConverter());
            _jsonOptions.Converters.Add(new WarehouseDeliveryDayJsonConverter());
            _jsonOptions.Converters.Add(new WarehouseDeliveryDaysJsonConverter());
            _jsonOptions.Converters.Add(new WarehouseDeliveryInstructionsJsonConverter());
            _jsonOptions.Converters.Add(new WarehouseListJsonConverter());
            _jsonOptions.Converters.Add(new WarehouseTransitTimesInnerJsonConverter());
            _jsonOptions.Converters.Add(new WebhookDeliveryJsonConverter());
            _jsonOptions.Converters.Add(new WebhookDeliveryListJsonConverter());
            _jsonOptions.Converters.Add(new WebhookEndpointJsonConverter());
            _jsonOptions.Converters.Add(new WebhookEndpointListJsonConverter());
            JsonSerializerOptionsProvider jsonSerializerOptionsProvider = new(_jsonOptions);
            _services.AddSingleton(jsonSerializerOptionsProvider);
            _services.AddSingleton<IApiFactory, ApiFactory>();
            _services.AddSingleton<AlertsAndChecksApiEvents>();
            _services.AddSingleton<AutomationsApiEvents>();
            _services.AddSingleton<BIFeedsApiEvents>();
            _services.AddSingleton<CompaniesApiEvents>();
            _services.AddSingleton<CustomerLinksApiEvents>();
            _services.AddSingleton<DocumentsApiEvents>();
            _services.AddSingleton<ERPFormsApiEvents>();
            _services.AddSingleton<ERPSandboxApiEvents>();
            _services.AddSingleton<ERPSetupsApiEvents>();
            _services.AddSingleton<EmailsApiEvents>();
            _services.AddSingleton<EmailsAndClaimPacksApiEvents>();
            _services.AddSingleton<FreeTimeApiEvents>();
            _services.AddSingleton<LabelsApiEvents>();
            _services.AddSingleton<OrganizationApiEvents>();
            _services.AddSingleton<PackingLinesApiEvents>();
            _services.AddSingleton<PreAllocationsApiEvents>();
            _services.AddSingleton<ProductsAndOrdersApiEvents>();
            _services.AddSingleton<SavedViewsApiEvents>();
            _services.AddSingleton<ShipmentActionsApiEvents>();
            _services.AddSingleton<ShipmentNotesApiEvents>();
            _services.AddSingleton<ShipmentsApiEvents>();
            _services.AddSingleton<SpecificationApiEvents>();
            _services.AddSingleton<WarehouseApiEvents>();
            _services.AddSingleton<WebhooksApiEvents>();
            OnHostConfigurationCreated();
        }

        /// <summary>
        /// Configures the HttpClients.
        /// </summary>
        /// <param name="builder"></param>
        /// <returns></returns>
        public HostConfiguration AddApiHttpClients(Action<IHttpClientBuilder>? builder = null)
        {
            return AddApiHttpClients((Action<IServiceProvider, HttpClient>?)null, builder);
        }

        /// <summary>
        /// Configures the HttpClients.
        /// </summary>
        /// <param name="client"></param>
        /// <param name="builder"></param>
        /// <returns></returns>
        public HostConfiguration AddApiHttpClients(
            Action<HttpClient>? client,
            Action<IHttpClientBuilder>? builder = null)
        {
            var wrapped = client != null ? new Action<IServiceProvider, HttpClient>((_, httpClient) =>
            {
                client(httpClient);
            }) : null;
            return AddApiHttpClients(wrapped, builder);
        }

        /// <summary>
        /// Configures the HttpClients.
        /// </summary>
        /// <param name="client"></param>
        /// <param name="builder"></param>
        /// <returns></returns>
        public HostConfiguration AddApiHttpClients(
            Action<IServiceProvider, HttpClient>? client,
            Action<IHttpClientBuilder>? builder = null)
        {
            if (client == null)
                client = (_, c) => c.BaseAddress = new Uri(ClientUtils.BASE_ADDRESS);

            List<IHttpClientBuilder> builders = new List<IHttpClientBuilder>();

            builders.Add(_services.AddHttpClient<IAlertsAndChecksApi, AlertsAndChecksApi>("Trackberry.Api.IAlertsAndChecksApi", client));
            builders.Add(_services.AddHttpClient<IAutomationsApi, AutomationsApi>("Trackberry.Api.IAutomationsApi", client));
            builders.Add(_services.AddHttpClient<IBIFeedsApi, BIFeedsApi>("Trackberry.Api.IBIFeedsApi", client));
            builders.Add(_services.AddHttpClient<ICompaniesApi, CompaniesApi>("Trackberry.Api.ICompaniesApi", client));
            builders.Add(_services.AddHttpClient<ICustomerLinksApi, CustomerLinksApi>("Trackberry.Api.ICustomerLinksApi", client));
            builders.Add(_services.AddHttpClient<IDocumentsApi, DocumentsApi>("Trackberry.Api.IDocumentsApi", client));
            builders.Add(_services.AddHttpClient<IERPFormsApi, ERPFormsApi>("Trackberry.Api.IERPFormsApi", client));
            builders.Add(_services.AddHttpClient<IERPSandboxApi, ERPSandboxApi>("Trackberry.Api.IERPSandboxApi", client));
            builders.Add(_services.AddHttpClient<IERPSetupsApi, ERPSetupsApi>("Trackberry.Api.IERPSetupsApi", client));
            builders.Add(_services.AddHttpClient<IEmailsApi, EmailsApi>("Trackberry.Api.IEmailsApi", client));
            builders.Add(_services.AddHttpClient<IEmailsAndClaimPacksApi, EmailsAndClaimPacksApi>("Trackberry.Api.IEmailsAndClaimPacksApi", client));
            builders.Add(_services.AddHttpClient<IFreeTimeApi, FreeTimeApi>("Trackberry.Api.IFreeTimeApi", client));
            builders.Add(_services.AddHttpClient<ILabelsApi, LabelsApi>("Trackberry.Api.ILabelsApi", client));
            builders.Add(_services.AddHttpClient<IOrganizationApi, OrganizationApi>("Trackberry.Api.IOrganizationApi", client));
            builders.Add(_services.AddHttpClient<IPackingLinesApi, PackingLinesApi>("Trackberry.Api.IPackingLinesApi", client));
            builders.Add(_services.AddHttpClient<IPreAllocationsApi, PreAllocationsApi>("Trackberry.Api.IPreAllocationsApi", client));
            builders.Add(_services.AddHttpClient<IProductsAndOrdersApi, ProductsAndOrdersApi>("Trackberry.Api.IProductsAndOrdersApi", client));
            builders.Add(_services.AddHttpClient<ISavedViewsApi, SavedViewsApi>("Trackberry.Api.ISavedViewsApi", client));
            builders.Add(_services.AddHttpClient<IShipmentActionsApi, ShipmentActionsApi>("Trackberry.Api.IShipmentActionsApi", client));
            builders.Add(_services.AddHttpClient<IShipmentNotesApi, ShipmentNotesApi>("Trackberry.Api.IShipmentNotesApi", client));
            builders.Add(_services.AddHttpClient<IShipmentsApi, ShipmentsApi>("Trackberry.Api.IShipmentsApi", client));
            builders.Add(_services.AddHttpClient<ISpecificationApi, SpecificationApi>("Trackberry.Api.ISpecificationApi", client));
            builders.Add(_services.AddHttpClient<IWarehouseApi, WarehouseApi>("Trackberry.Api.IWarehouseApi", client));
            builders.Add(_services.AddHttpClient<IWebhooksApi, WebhooksApi>("Trackberry.Api.IWebhooksApi", client));

            foreach (IHttpClientBuilder instance in builders)
            {
                bool suppressDefault = false;
                OnAddApiHttpClientBuilder(instance, builder, ref suppressDefault);
                if (!suppressDefault)
                    builder?.Invoke(instance);
            }

            HttpClientsAdded = true;

            return this;
        }

        /// <summary>
        /// Applies configuration to each HttpClient.
        /// Implement this partial method to prepend configuration, invoke <paramref name="userBuilder"/> at the
        /// desired position, and append further configuration. Set <paramref name="suppressDefault"/> to
        /// <c>true</c> when you invoke <paramref name="userBuilder"/> yourself to prevent a second invocation,
        /// or to ignore the user's builder entirely.
        /// If this method is not implemented, <paramref name="userBuilder"/> is invoked automatically.
        /// </summary>
        /// <param name="builder">The <see cref="IHttpClientBuilder"/> to configure.</param>
        /// <param name="userBuilder">The caller-supplied builder action, or <c>null</c> if none was provided.</param>
        /// <param name="suppressDefault">Set to <c>true</c> to prevent the default invocation of <paramref name="userBuilder"/>.</param>
        partial void OnAddApiHttpClientBuilder(IHttpClientBuilder builder, Action<IHttpClientBuilder>? userBuilder, ref bool suppressDefault);

        /// <summary>
        /// Called at the end of the constructor after all JSON converters and services are registered.
        /// Implement this partial method to further configure <c>_jsonOptions</c> or register additional singletons via <c>_services</c>.
        /// </summary>
        partial void OnHostConfigurationCreated();

        /// <summary>
        /// Called after all services have been registered.
        /// Implement this partial method to register additional services.
        /// </summary>
        /// <param name="services"></param>
        partial void OnServicesAdded(IServiceCollection services);

        internal void NotifyServicesAdded(IServiceCollection services) => OnServicesAdded(services);

        /// <summary>
        /// Configures the JsonSerializerSettings
        /// </summary>
        /// <param name="options"></param>
        /// <returns></returns>
        public HostConfiguration ConfigureJsonOptions(Action<JsonSerializerOptions> options)
        {
            options(_jsonOptions);

            return this;
        }

        /// <summary>
        /// Adds tokens to your IServiceCollection
        /// </summary>
        /// <typeparam name="TTokenBase"></typeparam>
        /// <param name="token"></param>
        /// <returns></returns>
        public HostConfiguration AddTokens<TTokenBase>(TTokenBase token) where TTokenBase : TokenBase
        {
            return AddTokens(new TTokenBase[]{ token });
        }

        /// <summary>
        /// Adds tokens to your IServiceCollection
        /// </summary>
        /// <typeparam name="TTokenBase"></typeparam>
        /// <param name="tokens"></param>
        /// <returns></returns>
        public HostConfiguration AddTokens<TTokenBase>(IEnumerable<TTokenBase> tokens) where TTokenBase : TokenBase
        {
            TokenContainer<TTokenBase> container = new TokenContainer<TTokenBase>(tokens);
            _services.AddSingleton(services => container);

            return this;
        }

        /// <summary>
        /// Adds a token provider to your IServiceCollection
        /// </summary>
        /// <typeparam name="TTokenProvider"></typeparam>
        /// <typeparam name="TTokenBase"></typeparam>
        /// <returns></returns>
        public HostConfiguration UseProvider<TTokenProvider, TTokenBase>() 
            where TTokenProvider : TokenProvider<TTokenBase>
            where TTokenBase : TokenBase
        {
            _services.AddSingleton<TTokenProvider>();
            _services.AddSingleton<TokenProvider<TTokenBase>>(services => services.GetRequiredService<TTokenProvider>());

            return this;
        }
    }
}
