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
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trackberry.Model;
using System.Runtime.CompilerServices;
using System.Net.Http.Headers;

[assembly: InternalsVisibleTo("Trackberry.Test")]

namespace Trackberry.Client
{
    /// <summary>
    /// Utility functions providing some benefit to API client consumers.
    /// </summary>
    public static partial class ClientUtils
    {

        /// <summary>
        /// A delegate for events.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        /// <returns></returns>
        public delegate void EventHandler<T>(object sender, T e) where T : EventArgs;

        /// <summary>
        /// Returns true when deserialization succeeds.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="json"></param>
        /// <param name="options"></param>
        /// <param name="result"></param>
        /// <returns></returns>
        public static bool TryDeserialize<T>(string json, JsonSerializerOptions options, [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out T? result)
        {
            try
            {
                result = JsonSerializer.Deserialize<T>(json, options);
                return result != null;
            }
            catch (Exception)
            {
                result = default;
                return false;
            }
        }

        /// <summary>
        /// Returns true when deserialization succeeds.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="reader"></param>
        /// <param name="options"></param>
        /// <param name="result"></param>
        /// <returns></returns>
        public static bool TryDeserialize<T>(ref Utf8JsonReader reader, JsonSerializerOptions options, [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out T? result)
        {
            try
            {
                result = JsonSerializer.Deserialize<T>(ref reader, options);
                return result != null;
            }
            catch (Exception)
            {
                result = default;
                return false;
            }
        }

        /// <summary>
        /// If parameter is DateTime, output in a formatted string (default ISO 8601), customizable with Configuration.DateTime.
        /// If parameter is a list, join the list with ",".
        /// Otherwise just return the string.
        /// </summary>
        /// <param name="obj">The parameter (header, path, query, form).</param>
        /// <param name="format">The DateTime serialization format.</param>
        /// <returns>Formatted string.</returns>
        public static string? ParameterToString(object? obj, string? format = ISO8601_DATETIME_FORMAT)
        {
            if (obj is DateTime dateTime)
                // Return a formatted date string - Can be customized with Configuration.DateTimeFormat
                // Defaults to an ISO 8601, using the known as a Round-trip date/time pattern ("o")
                // https://msdn.microsoft.com/en-us/library/az4se3k1(v=vs.110).aspx#Anchor_8
                // For example: 2009-06-15T13:45:30.0000000
                return dateTime.ToString(format);
            if (obj is DateTimeOffset dateTimeOffset)
                // Return a formatted date string - Can be customized with Configuration.DateTimeFormat
                // Defaults to an ISO 8601, using the known as a Round-trip date/time pattern ("o")
                // https://msdn.microsoft.com/en-us/library/az4se3k1(v=vs.110).aspx#Anchor_8
                // For example: 2009-06-15T13:45:30.0000000
                return dateTimeOffset.ToString(format);
            if (obj is DateOnly dateOnly)
                return dateOnly.ToString(format);
            if (obj is bool boolean)
                return boolean
                    ? "true"
                    : "false";
            if (obj is Automation.ObjectEnum automationObjectEnum)
                return Automation.ObjectEnumToJsonValue(automationObjectEnum);
            if (obj is Automation.SubjectEnum automationSubjectEnum)
                return Automation.SubjectEnumToJsonValue(automationSubjectEnum);
            if (obj is Automation.TriggerEnum automationTriggerEnum)
                return Automation.TriggerEnumToJsonValue(automationTriggerEnum);
            if (obj is AutomationActionsInner.KeyEnum automationActionsInnerKeyEnum)
                return AutomationActionsInner.KeyEnumToJsonValue(automationActionsInnerKeyEnum);
            if (obj is AutomationActionsInner.KindEnum automationActionsInnerKindEnum)
                return AutomationActionsInner.KindEnumToJsonValue(automationActionsInnerKindEnum);
            if (obj is AutomationBackfill.ObjectEnum automationBackfillObjectEnum)
                return AutomationBackfill.ObjectEnumToJsonValue(automationBackfillObjectEnum);
            if (obj is AutomationBackfill.SubjectEnum automationBackfillSubjectEnum)
                return AutomationBackfill.SubjectEnumToJsonValue(automationBackfillSubjectEnum);
            if (obj is AutomationConditionsInner.FieldEnum automationConditionsInnerFieldEnum)
                return AutomationConditionsInner.FieldEnumToJsonValue(automationConditionsInnerFieldEnum);
            if (obj is AutomationConditionsInner.OperatorEnum automationConditionsInnerOperatorEnum)
                return AutomationConditionsInner.OperatorEnumToJsonValue(automationConditionsInnerOperatorEnum);
            if (obj is AutomationList.ObjectEnum automationListObjectEnum)
                return AutomationList.ObjectEnumToJsonValue(automationListObjectEnum);
            if (obj is AutomationRun.ObjectEnum automationRunObjectEnum)
                return AutomationRun.ObjectEnumToJsonValue(automationRunObjectEnum);
            if (obj is AutomationRun.SubjectEnum automationRunSubjectEnum)
                return AutomationRun.SubjectEnumToJsonValue(automationRunSubjectEnum);
            if (obj is AutomationRun.StatusEnum automationRunStatusEnum)
                return AutomationRun.StatusEnumToJsonValue(automationRunStatusEnum);
            if (obj is AutomationRunList.ObjectEnum automationRunListObjectEnum)
                return AutomationRunList.ObjectEnumToJsonValue(automationRunListObjectEnum);
            if (obj is CarrierFreeTime.ObjectEnum carrierFreeTimeObjectEnum)
                return CarrierFreeTime.ObjectEnumToJsonValue(carrierFreeTimeObjectEnum);
            if (obj is CarrierFreeTime.DayBasisEnum carrierFreeTimeDayBasisEnum)
                return CarrierFreeTime.DayBasisEnumToJsonValue(carrierFreeTimeDayBasisEnum);
            if (obj is CarrierFreeTimeList.ObjectEnum carrierFreeTimeListObjectEnum)
                return CarrierFreeTimeList.ObjectEnumToJsonValue(carrierFreeTimeListObjectEnum);
            if (obj is CfsRelease.ObjectEnum cfsReleaseObjectEnum)
                return CfsRelease.ObjectEnumToJsonValue(cfsReleaseObjectEnum);
            if (obj is CfsRelease.SourceEnum cfsReleaseSourceEnum)
                return CfsRelease.SourceEnumToJsonValue(cfsReleaseSourceEnum);
            if (obj is ChangeShipmentTransportReference200Response.ObjectEnum changeShipmentTransportReference200ResponseObjectEnum)
                return ChangeShipmentTransportReference200Response.ObjectEnumToJsonValue(changeShipmentTransportReference200ResponseObjectEnum);
            if (obj is ChangeShipmentTransportReference200Response.ErpStatusEnum changeShipmentTransportReference200ResponseErpStatusEnum)
                return ChangeShipmentTransportReference200Response.ErpStatusEnumToJsonValue(changeShipmentTransportReference200ResponseErpStatusEnum);
            if (obj is ChangeShipmentTransportReference200Response.StatusEnum changeShipmentTransportReference200ResponseStatusEnum)
                return ChangeShipmentTransportReference200Response.StatusEnumToJsonValue(changeShipmentTransportReference200ResponseStatusEnum);
            if (obj is ChangeShipmentTransportReference200Response.TransportReferenceTypeEnum changeShipmentTransportReference200ResponseTransportReferenceTypeEnum)
                return ChangeShipmentTransportReference200Response.TransportReferenceTypeEnumToJsonValue(changeShipmentTransportReference200ResponseTransportReferenceTypeEnum);
            if (obj is ChangeShipmentTransportReference200Response.TransportTypeEnum changeShipmentTransportReference200ResponseTransportTypeEnum)
                return ChangeShipmentTransportReference200Response.TransportTypeEnumToJsonValue(changeShipmentTransportReference200ResponseTransportTypeEnum);
            if (obj is ChangeShipmentTransportReference200Response.LoadTypeEnum changeShipmentTransportReference200ResponseLoadTypeEnum)
                return ChangeShipmentTransportReference200Response.LoadTypeEnumToJsonValue(changeShipmentTransportReference200ResponseLoadTypeEnum);
            if (obj is ChangeShipmentTransportReference200Response.CargoTypeEnum changeShipmentTransportReference200ResponseCargoTypeEnum)
                return ChangeShipmentTransportReference200Response.CargoTypeEnumToJsonValue(changeShipmentTransportReference200ResponseCargoTypeEnum);
            if (obj is ChangeShipmentTransportReference200Response.DealTypeEnum changeShipmentTransportReference200ResponseDealTypeEnum)
                return ChangeShipmentTransportReference200Response.DealTypeEnumToJsonValue(changeShipmentTransportReference200ResponseDealTypeEnum);
            if (obj is ChangeShipmentTransportReference200Response.DealTypeSourceEnum changeShipmentTransportReference200ResponseDealTypeSourceEnum)
                return ChangeShipmentTransportReference200Response.DealTypeSourceEnumToJsonValue(changeShipmentTransportReference200ResponseDealTypeSourceEnum);
            if (obj is ChangeShipmentTransportReferenceRequest.TransportTypeEnum changeShipmentTransportReferenceRequestTransportTypeEnum)
                return ChangeShipmentTransportReferenceRequest.TransportTypeEnumToJsonValue(changeShipmentTransportReferenceRequestTransportTypeEnum);
            if (obj is CheckAcknowledgement.ObjectEnum checkAcknowledgementObjectEnum)
                return CheckAcknowledgement.ObjectEnumToJsonValue(checkAcknowledgementObjectEnum);
            if (obj is CheckRun.ObjectEnum checkRunObjectEnum)
                return CheckRun.ObjectEnumToJsonValue(checkRunObjectEnum);
            if (obj is CheckRun.StatusEnum checkRunStatusEnum)
                return CheckRun.StatusEnumToJsonValue(checkRunStatusEnum);
            if (obj is ClaimNotice.ObjectEnum claimNoticeObjectEnum)
                return ClaimNotice.ObjectEnumToJsonValue(claimNoticeObjectEnum);
            if (obj is ClaimNotice.KindEnum claimNoticeKindEnum)
                return ClaimNotice.KindEnumToJsonValue(claimNoticeKindEnum);
            if (obj is ClaimNoticeDetail.ObjectEnum claimNoticeDetailObjectEnum)
                return ClaimNoticeDetail.ObjectEnumToJsonValue(claimNoticeDetailObjectEnum);
            if (obj is ClaimNoticeDetail.KindEnum claimNoticeDetailKindEnum)
                return ClaimNoticeDetail.KindEnumToJsonValue(claimNoticeDetailKindEnum);
            if (obj is ClaimNoticeList.ObjectEnum claimNoticeListObjectEnum)
                return ClaimNoticeList.ObjectEnumToJsonValue(claimNoticeListObjectEnum);
            if (obj is ClaimPack.ObjectEnum claimPackObjectEnum)
                return ClaimPack.ObjectEnumToJsonValue(claimPackObjectEnum);
            if (obj is ClaimPack.StatusEnum claimPackStatusEnum)
                return ClaimPack.StatusEnumToJsonValue(claimPackStatusEnum);
            if (obj is Company.ObjectEnum companyObjectEnum)
                return Company.ObjectEnumToJsonValue(companyObjectEnum);
            if (obj is Company.RolesEnum companyRolesEnum)
                return Company.RolesEnumToJsonValue(companyRolesEnum);
            if (obj is Company.DefaultDealTypeEnum companyDefaultDealTypeEnum)
                return Company.DefaultDealTypeEnumToJsonValue(companyDefaultDealTypeEnum);
            if (obj is CompanyList.ObjectEnum companyListObjectEnum)
                return CompanyList.ObjectEnumToJsonValue(companyListObjectEnum);
            if (obj is Container.ObjectEnum containerObjectEnum)
                return Container.ObjectEnumToJsonValue(containerObjectEnum);
            if (obj is Container.CargoTypeEnum containerCargoTypeEnum)
                return Container.CargoTypeEnumToJsonValue(containerCargoTypeEnum);
            if (obj is CreateCompanyRequest.RolesEnum createCompanyRequestRolesEnum)
                return CreateCompanyRequest.RolesEnumToJsonValue(createCompanyRequestRolesEnum);
            if (obj is CreateCompanyRequest.DefaultDealTypeEnum createCompanyRequestDefaultDealTypeEnum)
                return CreateCompanyRequest.DefaultDealTypeEnumToJsonValue(createCompanyRequestDefaultDealTypeEnum);
            if (obj is CreateExpectedShipmentsRequest.PriceBasisEnum createExpectedShipmentsRequestPriceBasisEnum)
                return CreateExpectedShipmentsRequest.PriceBasisEnumToJsonValue(createExpectedShipmentsRequestPriceBasisEnum);
            if (obj is CreatePackingLinePreallocationRequest.PriceBasisEnum createPackingLinePreallocationRequestPriceBasisEnum)
                return CreatePackingLinePreallocationRequest.PriceBasisEnumToJsonValue(createPackingLinePreallocationRequestPriceBasisEnum);
            if (obj is DeleteDocument200Response.ObjectEnum deleteDocument200ResponseObjectEnum)
                return DeleteDocument200Response.ObjectEnumToJsonValue(deleteDocument200ResponseObjectEnum);
            if (obj is DeleteDocument200Response.TypeEnum deleteDocument200ResponseTypeEnum)
                return DeleteDocument200Response.TypeEnumToJsonValue(deleteDocument200ResponseTypeEnum);
            if (obj is DeleteDocument200Response.SourceEnum deleteDocument200ResponseSourceEnum)
                return DeleteDocument200Response.SourceEnumToJsonValue(deleteDocument200ResponseSourceEnum);
            if (obj is DeleteDocument200Response.ParseStatusEnum deleteDocument200ResponseParseStatusEnum)
                return DeleteDocument200Response.ParseStatusEnumToJsonValue(deleteDocument200ResponseParseStatusEnum);
            if (obj is DeleteDocument200Response.RelevanceEnum deleteDocument200ResponseRelevanceEnum)
                return DeleteDocument200Response.RelevanceEnumToJsonValue(deleteDocument200ResponseRelevanceEnum);
            if (obj is DismissHeldEmail200Response.ObjectEnum dismissHeldEmail200ResponseObjectEnum)
                return DismissHeldEmail200Response.ObjectEnumToJsonValue(dismissHeldEmail200ResponseObjectEnum);
            if (obj is Document.ObjectEnum documentObjectEnum)
                return Document.ObjectEnumToJsonValue(documentObjectEnum);
            if (obj is Document.TypeEnum documentTypeEnum)
                return Document.TypeEnumToJsonValue(documentTypeEnum);
            if (obj is Document.SourceEnum documentSourceEnum)
                return Document.SourceEnumToJsonValue(documentSourceEnum);
            if (obj is Document.ParseStatusEnum documentParseStatusEnum)
                return Document.ParseStatusEnumToJsonValue(documentParseStatusEnum);
            if (obj is Document.RelevanceEnum documentRelevanceEnum)
                return Document.RelevanceEnumToJsonValue(documentRelevanceEnum);
            if (obj is DocumentData.ObjectEnum documentDataObjectEnum)
                return DocumentData.ObjectEnumToJsonValue(documentDataObjectEnum);
            if (obj is DocumentData.SchemaEnum documentDataSchemaEnum)
                return DocumentData.SchemaEnumToJsonValue(documentDataSchemaEnum);
            if (obj is DocumentList.ObjectEnum documentListObjectEnum)
                return DocumentList.ObjectEnumToJsonValue(documentListObjectEnum);
            if (obj is EmailAnalysis.ObjectEnum emailAnalysisObjectEnum)
                return EmailAnalysis.ObjectEnumToJsonValue(emailAnalysisObjectEnum);
            if (obj is EmailPreview.ObjectEnum emailPreviewObjectEnum)
                return EmailPreview.ObjectEnumToJsonValue(emailPreviewObjectEnum);
            if (obj is EmailPreview.ActionEnum emailPreviewActionEnum)
                return EmailPreview.ActionEnumToJsonValue(emailPreviewActionEnum);
            if (obj is EmailReceipt.ObjectEnum emailReceiptObjectEnum)
                return EmailReceipt.ObjectEnumToJsonValue(emailReceiptObjectEnum);
            if (obj is EmailReceipt.ActionEnum emailReceiptActionEnum)
                return EmailReceipt.ActionEnumToJsonValue(emailReceiptActionEnum);
            if (obj is EmailReceipt.StatusEnum emailReceiptStatusEnum)
                return EmailReceipt.StatusEnumToJsonValue(emailReceiptStatusEnum);
            if (obj is EmailSuggestion.ObjectEnum emailSuggestionObjectEnum)
                return EmailSuggestion.ObjectEnumToJsonValue(emailSuggestionObjectEnum);
            if (obj is ErpConfirmation.ObjectEnum erpConfirmationObjectEnum)
                return ErpConfirmation.ObjectEnumToJsonValue(erpConfirmationObjectEnum);
            if (obj is ErpConsignment.ObjectEnum erpConsignmentObjectEnum)
                return ErpConsignment.ObjectEnumToJsonValue(erpConsignmentObjectEnum);
            if (obj is ErpConsignment.GroupingEnum erpConsignmentGroupingEnum)
                return ErpConsignment.GroupingEnumToJsonValue(erpConsignmentGroupingEnum);
            if (obj is ErpConsignment.DealTypeEnum erpConsignmentDealTypeEnum)
                return ErpConsignment.DealTypeEnumToJsonValue(erpConsignmentDealTypeEnum);
            if (obj is ErpConsignment.DealTypeSourceEnum erpConsignmentDealTypeSourceEnum)
                return ErpConsignment.DealTypeSourceEnumToJsonValue(erpConsignmentDealTypeSourceEnum);
            if (obj is ErpConsignmentGroup.ObjectEnum erpConsignmentGroupObjectEnum)
                return ErpConsignmentGroup.ObjectEnumToJsonValue(erpConsignmentGroupObjectEnum);
            if (obj is ErpConsignmentGroup.PriceUnitEnum erpConsignmentGroupPriceUnitEnum)
                return ErpConsignmentGroup.PriceUnitEnumToJsonValue(erpConsignmentGroupPriceUnitEnum);
            if (obj is ErpConsignmentLine.ObjectEnum erpConsignmentLineObjectEnum)
                return ErpConsignmentLine.ObjectEnumToJsonValue(erpConsignmentLineObjectEnum);
            if (obj is ErpConsignmentLine.PriceUnitEnum erpConsignmentLinePriceUnitEnum)
                return ErpConsignmentLine.PriceUnitEnumToJsonValue(erpConsignmentLinePriceUnitEnum);
            if (obj is ErpConsignmentLinesInner.ObjectEnum erpConsignmentLinesInnerObjectEnum)
                return ErpConsignmentLinesInner.ObjectEnumToJsonValue(erpConsignmentLinesInnerObjectEnum);
            if (obj is ErpConsignmentWarningsInner.CodeEnum erpConsignmentWarningsInnerCodeEnum)
                return ErpConsignmentWarningsInner.CodeEnumToJsonValue(erpConsignmentWarningsInnerCodeEnum);
            if (obj is ErpEntry.ObjectEnum erpEntryObjectEnum)
                return ErpEntry.ObjectEnumToJsonValue(erpEntryObjectEnum);
            if (obj is ErpEntryChecksInner.ResultEnum erpEntryChecksInnerResultEnum)
                return ErpEntryChecksInner.ResultEnumToJsonValue(erpEntryChecksInnerResultEnum);
            if (obj is ErpEntryList.ObjectEnum erpEntryListObjectEnum)
                return ErpEntryList.ObjectEnumToJsonValue(erpEntryListObjectEnum);
            if (obj is ErpEntryPicture.ObjectEnum erpEntryPictureObjectEnum)
                return ErpEntryPicture.ObjectEnumToJsonValue(erpEntryPictureObjectEnum);
            if (obj is ErpEntryPicture.ContentTypeEnum erpEntryPictureContentTypeEnum)
                return ErpEntryPicture.ContentTypeEnumToJsonValue(erpEntryPictureContentTypeEnum);
            if (obj is ErpEntrySummary.ObjectEnum erpEntrySummaryObjectEnum)
                return ErpEntrySummary.ObjectEnumToJsonValue(erpEntrySummaryObjectEnum);
            if (obj is ErpExport.ObjectEnum erpExportObjectEnum)
                return ErpExport.ObjectEnumToJsonValue(erpExportObjectEnum);
            if (obj is ErpFormReading.ObjectEnum erpFormReadingObjectEnum)
                return ErpFormReading.ObjectEnumToJsonValue(erpFormReadingObjectEnum);
            if (obj is ErpFormReading.StatusEnum erpFormReadingStatusEnum)
                return ErpFormReading.StatusEnumToJsonValue(erpFormReadingStatusEnum);
            if (obj is ErpFormReading.ErrorCodeEnum erpFormReadingErrorCodeEnum)
                return ErpFormReading.ErrorCodeEnumToJsonValue(erpFormReadingErrorCodeEnum);
            if (obj is ErpImportError.CodeEnum erpImportErrorCodeEnum)
                return ErpImportError.CodeEnumToJsonValue(erpImportErrorCodeEnum);
            if (obj is ErpImportError.ResolutionEnum erpImportErrorResolutionEnum)
                return ErpImportError.ResolutionEnumToJsonValue(erpImportErrorResolutionEnum);
            if (obj is ErpImportReport.ObjectEnum erpImportReportObjectEnum)
                return ErpImportReport.ObjectEnumToJsonValue(erpImportReportObjectEnum);
            if (obj is ErpImportReportList.ObjectEnum erpImportReportListObjectEnum)
                return ErpImportReportList.ObjectEnumToJsonValue(erpImportReportListObjectEnum);
            if (obj is ErpImportRetry.ObjectEnum erpImportRetryObjectEnum)
                return ErpImportRetry.ObjectEnumToJsonValue(erpImportRetryObjectEnum);
            if (obj is ErpImportRetry.NextStepEnum erpImportRetryNextStepEnum)
                return ErpImportRetry.NextStepEnumToJsonValue(erpImportRetryNextStepEnum);
            if (obj is ErpReservation.ObjectEnum erpReservationObjectEnum)
                return ErpReservation.ObjectEnumToJsonValue(erpReservationObjectEnum);
            if (obj is ErpReservation.ReleaseReasonEnum erpReservationReleaseReasonEnum)
                return ErpReservation.ReleaseReasonEnumToJsonValue(erpReservationReleaseReasonEnum);
            if (obj is ErpSetup.ObjectEnum erpSetupObjectEnum)
                return ErpSetup.ObjectEnumToJsonValue(erpSetupObjectEnum);
            if (obj is ErpSetupList.ObjectEnum erpSetupListObjectEnum)
                return ErpSetupList.ObjectEnumToJsonValue(erpSetupListObjectEnum);
            if (obj is ErpSetupSummary.ObjectEnum erpSetupSummaryObjectEnum)
                return ErpSetupSummary.ObjectEnumToJsonValue(erpSetupSummaryObjectEnum);
            if (obj is ErrorError.TypeEnum errorErrorTypeEnum)
                return ErrorError.TypeEnumToJsonValue(errorErrorTypeEnum);
            if (obj is ErrorError.CodeEnum errorErrorCodeEnum)
                return ErrorError.CodeEnumToJsonValue(errorErrorCodeEnum);
            if (obj is EtaRevision.ObjectEnum etaRevisionObjectEnum)
                return EtaRevision.ObjectEnumToJsonValue(etaRevisionObjectEnum);
            if (obj is ExpectedCosts.ObjectEnum expectedCostsObjectEnum)
                return ExpectedCosts.ObjectEnumToJsonValue(expectedCostsObjectEnum);
            if (obj is ExpectedCostsContainersInner.StateEnum expectedCostsContainersInnerStateEnum)
                return ExpectedCostsContainersInner.StateEnumToJsonValue(expectedCostsContainersInnerStateEnum);
            if (obj is ExpectedCostsContainersInnerFlagsInner.KeyEnum expectedCostsContainersInnerFlagsInnerKeyEnum)
                return ExpectedCostsContainersInnerFlagsInner.KeyEnumToJsonValue(expectedCostsContainersInnerFlagsInnerKeyEnum);
            if (obj is ExpectedCostsContainersInnerLinesInner.KindEnum expectedCostsContainersInnerLinesInnerKindEnum)
                return ExpectedCostsContainersInnerLinesInner.KindEnumToJsonValue(expectedCostsContainersInnerLinesInnerKindEnum);
            if (obj is ExpectedCostsContainersInnerLinesInner.StateEnum expectedCostsContainersInnerLinesInnerStateEnum)
                return ExpectedCostsContainersInnerLinesInner.StateEnumToJsonValue(expectedCostsContainersInnerLinesInnerStateEnum);
            if (obj is ExpectedShipment.ObjectEnum expectedShipmentObjectEnum)
                return ExpectedShipment.ObjectEnumToJsonValue(expectedShipmentObjectEnum);
            if (obj is ExpectedShipment.StatusEnum expectedShipmentStatusEnum)
                return ExpectedShipment.StatusEnumToJsonValue(expectedShipmentStatusEnum);
            if (obj is ExpectedShipment.PriceBasisEnum expectedShipmentPriceBasisEnum)
                return ExpectedShipment.PriceBasisEnumToJsonValue(expectedShipmentPriceBasisEnum);
            if (obj is ExpectedShipment.MatchSourceEnum expectedShipmentMatchSourceEnum)
                return ExpectedShipment.MatchSourceEnumToJsonValue(expectedShipmentMatchSourceEnum);
            if (obj is ExpectedShipmentDocumentsInner.KindEnum expectedShipmentDocumentsInnerKindEnum)
                return ExpectedShipmentDocumentsInner.KindEnumToJsonValue(expectedShipmentDocumentsInnerKindEnum);
            if (obj is ExpectedShipmentList.ObjectEnum expectedShipmentListObjectEnum)
                return ExpectedShipmentList.ObjectEnumToJsonValue(expectedShipmentListObjectEnum);
            if (obj is ExpectedShipmentSuggestionsInner.ReasonsEnum expectedShipmentSuggestionsInnerReasonsEnum)
                return ExpectedShipmentSuggestionsInner.ReasonsEnumToJsonValue(expectedShipmentSuggestionsInnerReasonsEnum);
            if (obj is FreeTimeBucket.KindEnum freeTimeBucketKindEnum)
                return FreeTimeBucket.KindEnumToJsonValue(freeTimeBucketKindEnum);
            if (obj is FreeTimeBucket.FreeDaysBasisEnum freeTimeBucketFreeDaysBasisEnum)
                return FreeTimeBucket.FreeDaysBasisEnumToJsonValue(freeTimeBucketFreeDaysBasisEnum);
            if (obj is FreeTimeBucket.ChargeBasisEnum freeTimeBucketChargeBasisEnum)
                return FreeTimeBucket.ChargeBasisEnumToJsonValue(freeTimeBucketChargeBasisEnum);
            if (obj is FreeTimeBucket.StartEventEnum freeTimeBucketStartEventEnum)
                return FreeTimeBucket.StartEventEnumToJsonValue(freeTimeBucketStartEventEnum);
            if (obj is FreeTimeBucket.EndEventEnum freeTimeBucketEndEventEnum)
                return FreeTimeBucket.EndEventEnumToJsonValue(freeTimeBucketEndEventEnum);
            if (obj is FreeTimeBucket.TierModeEnum freeTimeBucketTierModeEnum)
                return FreeTimeBucket.TierModeEnumToJsonValue(freeTimeBucketTierModeEnum);
            if (obj is FreeTimeBucket.RateUnitEnum freeTimeBucketRateUnitEnum)
                return FreeTimeBucket.RateUnitEnumToJsonValue(freeTimeBucketRateUnitEnum);
            if (obj is FreeTimeBucket.ChargeStartEnum freeTimeBucketChargeStartEnum)
                return FreeTimeBucket.ChargeStartEnumToJsonValue(freeTimeBucketChargeStartEnum);
            if (obj is FreeTimeClock.ObjectEnum freeTimeClockObjectEnum)
                return FreeTimeClock.ObjectEnumToJsonValue(freeTimeClockObjectEnum);
            if (obj is FreeTimeClock.KindEnum freeTimeClockKindEnum)
                return FreeTimeClock.KindEnumToJsonValue(freeTimeClockKindEnum);
            if (obj is FreeTimeClock.StateEnum freeTimeClockStateEnum)
                return FreeTimeClock.StateEnumToJsonValue(freeTimeClockStateEnum);
            if (obj is FreeTimeClock.FreeDaysSourceEnum freeTimeClockFreeDaysSourceEnum)
                return FreeTimeClock.FreeDaysSourceEnumToJsonValue(freeTimeClockFreeDaysSourceEnum);
            if (obj is FreeTimeClock.FreeDaysBasisEnum freeTimeClockFreeDaysBasisEnum)
                return FreeTimeClock.FreeDaysBasisEnumToJsonValue(freeTimeClockFreeDaysBasisEnum);
            if (obj is FreeTimeClock.StartMilestoneEnum freeTimeClockStartMilestoneEnum)
                return FreeTimeClock.StartMilestoneEnumToJsonValue(freeTimeClockStartMilestoneEnum);
            if (obj is FreeTimeClock.EndMilestoneEnum freeTimeClockEndMilestoneEnum)
                return FreeTimeClock.EndMilestoneEnumToJsonValue(freeTimeClockEndMilestoneEnum);
            if (obj is FreeTimeRule.ObjectEnum freeTimeRuleObjectEnum)
                return FreeTimeRule.ObjectEnumToJsonValue(freeTimeRuleObjectEnum);
            if (obj is FreeTimeRule.StateEnum freeTimeRuleStateEnum)
                return FreeTimeRule.StateEnumToJsonValue(freeTimeRuleStateEnum);
            if (obj is FreeTimeRule.SourceEnum freeTimeRuleSourceEnum)
                return FreeTimeRule.SourceEnumToJsonValue(freeTimeRuleSourceEnum);
            if (obj is FreeTimeRule.PriceDateBasisEnum freeTimeRulePriceDateBasisEnum)
                return FreeTimeRule.PriceDateBasisEnumToJsonValue(freeTimeRulePriceDateBasisEnum);
            if (obj is FreeTimeRule.EquipmentEnum freeTimeRuleEquipmentEnum)
                return FreeTimeRule.EquipmentEnumToJsonValue(freeTimeRuleEquipmentEnum);
            if (obj is FreeTimeRule.BookingTypeEnum freeTimeRuleBookingTypeEnum)
                return FreeTimeRule.BookingTypeEnumToJsonValue(freeTimeRuleBookingTypeEnum);
            if (obj is FreeTimeRule.AppliesToEnum freeTimeRuleAppliesToEnum)
                return FreeTimeRule.AppliesToEnumToJsonValue(freeTimeRuleAppliesToEnum);
            if (obj is FreeTimeRuleList.ObjectEnum freeTimeRuleListObjectEnum)
                return FreeTimeRuleList.ObjectEnumToJsonValue(freeTimeRuleListObjectEnum);
            if (obj is FreeTimeSummary.ObjectEnum freeTimeSummaryObjectEnum)
                return FreeTimeSummary.ObjectEnumToJsonValue(freeTimeSummaryObjectEnum);
            if (obj is FreeTimeSummaryCollectBySkippedInner.ReasonEnum freeTimeSummaryCollectBySkippedInnerReasonEnum)
                return FreeTimeSummaryCollectBySkippedInner.ReasonEnumToJsonValue(freeTimeSummaryCollectBySkippedInnerReasonEnum);
            if (obj is FreeTimeSummaryEmptyReturn.UnloadingModeEnum freeTimeSummaryEmptyReturnUnloadingModeEnum)
                return FreeTimeSummaryEmptyReturn.UnloadingModeEnumToJsonValue(freeTimeSummaryEmptyReturnUnloadingModeEnum);
            if (obj is FreeTimeSummaryList.ObjectEnum freeTimeSummaryListObjectEnum)
                return FreeTimeSummaryList.ObjectEnumToJsonValue(freeTimeSummaryListObjectEnum);
            if (obj is FreeTimeTariff.ObjectEnum freeTimeTariffObjectEnum)
                return FreeTimeTariff.ObjectEnumToJsonValue(freeTimeTariffObjectEnum);
            if (obj is FreeTimeTariff.KindEnum freeTimeTariffKindEnum)
                return FreeTimeTariff.KindEnumToJsonValue(freeTimeTariffKindEnum);
            if (obj is FreeTimeTariff.PriceDateBasisEnum freeTimeTariffPriceDateBasisEnum)
                return FreeTimeTariff.PriceDateBasisEnumToJsonValue(freeTimeTariffPriceDateBasisEnum);
            if (obj is FreeTimeTariff.BilledToEnum freeTimeTariffBilledToEnum)
                return FreeTimeTariff.BilledToEnumToJsonValue(freeTimeTariffBilledToEnum);
            if (obj is FreeTimeTariff.ChargeTypeEnum freeTimeTariffChargeTypeEnum)
                return FreeTimeTariff.ChargeTypeEnumToJsonValue(freeTimeTariffChargeTypeEnum);
            if (obj is FreeTimeTariffIncludedInner.ItemEnum freeTimeTariffIncludedInnerItemEnum)
                return FreeTimeTariffIncludedInner.ItemEnumToJsonValue(freeTimeTariffIncludedInnerItemEnum);
            if (obj is FreeTimeTariffIncludedInner.IntoEnum freeTimeTariffIncludedInnerIntoEnum)
                return FreeTimeTariffIncludedInner.IntoEnumToJsonValue(freeTimeTariffIncludedInnerIntoEnum);
            if (obj is FreeTimeTariffList.ObjectEnum freeTimeTariffListObjectEnum)
                return FreeTimeTariffList.ObjectEnumToJsonValue(freeTimeTariffListObjectEnum);
            if (obj is FreeTimeTariffRulesInner.EquipmentEnum freeTimeTariffRulesInnerEquipmentEnum)
                return FreeTimeTariffRulesInner.EquipmentEnumToJsonValue(freeTimeTariffRulesInnerEquipmentEnum);
            if (obj is GoodsReceiptApplication.ObjectEnum goodsReceiptApplicationObjectEnum)
                return GoodsReceiptApplication.ObjectEnumToJsonValue(goodsReceiptApplicationObjectEnum);
            if (obj is HeldEmail.ObjectEnum heldEmailObjectEnum)
                return HeldEmail.ObjectEnumToJsonValue(heldEmailObjectEnum);
            if (obj is HeldEmailAuthentication.ResultEnum heldEmailAuthenticationResultEnum)
                return HeldEmailAuthentication.ResultEnumToJsonValue(heldEmailAuthenticationResultEnum);
            if (obj is HeldEmailAuthentication.FailureEnum heldEmailAuthenticationFailureEnum)
                return HeldEmailAuthentication.FailureEnumToJsonValue(heldEmailAuthenticationFailureEnum);
            if (obj is HeldEmailList.ObjectEnum heldEmailListObjectEnum)
                return HeldEmailList.ObjectEnumToJsonValue(heldEmailListObjectEnum);
            if (obj is InspectionReport.ObjectEnum inspectionReportObjectEnum)
                return InspectionReport.ObjectEnumToJsonValue(inspectionReportObjectEnum);
            if (obj is InspectionReport.PositionEnum inspectionReportPositionEnum)
                return InspectionReport.PositionEnumToJsonValue(inspectionReportPositionEnum);
            if (obj is InspectionReportList.ObjectEnum inspectionReportListObjectEnum)
                return InspectionReportList.ObjectEnumToJsonValue(inspectionReportListObjectEnum);
            if (obj is InspectionResult.ObjectEnum inspectionResultObjectEnum)
                return InspectionResult.ObjectEnumToJsonValue(inspectionResultObjectEnum);
            if (obj is KpiFeedRow.UnitEnum kpiFeedRowUnitEnum)
                return KpiFeedRow.UnitEnumToJsonValue(kpiFeedRowUnitEnum);
            if (obj is Label.ObjectEnum labelObjectEnum)
                return Label.ObjectEnumToJsonValue(labelObjectEnum);
            if (obj is Label.ColorEnum labelColorEnum)
                return Label.ColorEnumToJsonValue(labelColorEnum);
            if (obj is LabelList.ObjectEnum labelListObjectEnum)
                return LabelList.ObjectEnumToJsonValue(labelListObjectEnum);
            if (obj is ListFeedEvents200Response.ObjectEnum listFeedEvents200ResponseObjectEnum)
                return ListFeedEvents200Response.ObjectEnumToJsonValue(listFeedEvents200ResponseObjectEnum);
            if (obj is ListFeedEvents200Response.NameEnum listFeedEvents200ResponseNameEnum)
                return ListFeedEvents200Response.NameEnumToJsonValue(listFeedEvents200ResponseNameEnum);
            if (obj is ListFeedKpis200Response.ObjectEnum listFeedKpis200ResponseObjectEnum)
                return ListFeedKpis200Response.ObjectEnumToJsonValue(listFeedKpis200ResponseObjectEnum);
            if (obj is ListFeedKpis200Response.NameEnum listFeedKpis200ResponseNameEnum)
                return ListFeedKpis200Response.NameEnumToJsonValue(listFeedKpis200ResponseNameEnum);
            if (obj is ListFeedShipments200Response.ObjectEnum listFeedShipments200ResponseObjectEnum)
                return ListFeedShipments200Response.ObjectEnumToJsonValue(listFeedShipments200ResponseObjectEnum);
            if (obj is ListFeedShipments200Response.NameEnum listFeedShipments200ResponseNameEnum)
                return ListFeedShipments200Response.NameEnumToJsonValue(listFeedShipments200ResponseNameEnum);
            if (obj is MonitoringAlert.ObjectEnum monitoringAlertObjectEnum)
                return MonitoringAlert.ObjectEnumToJsonValue(monitoringAlertObjectEnum);
            if (obj is MonitoringAlert.KeyEnum monitoringAlertKeyEnum)
                return MonitoringAlert.KeyEnumToJsonValue(monitoringAlertKeyEnum);
            if (obj is MonitoringAlert.SeverityEnum monitoringAlertSeverityEnum)
                return MonitoringAlert.SeverityEnumToJsonValue(monitoringAlertSeverityEnum);
            if (obj is MonitoringAlert.GroupEnum monitoringAlertGroupEnum)
                return MonitoringAlert.GroupEnumToJsonValue(monitoringAlertGroupEnum);
            if (obj is MonitoringAlertList.ObjectEnum monitoringAlertListObjectEnum)
                return MonitoringAlertList.ObjectEnumToJsonValue(monitoringAlertListObjectEnum);
            if (obj is Organization.ObjectEnum organizationObjectEnum)
                return Organization.ObjectEnumToJsonValue(organizationObjectEnum);
            if (obj is OrganizationToken.ScopesEnum organizationTokenScopesEnum)
                return OrganizationToken.ScopesEnumToJsonValue(organizationTokenScopesEnum);
            if (obj is PackingLine.ObjectEnum packingLineObjectEnum)
                return PackingLine.ObjectEnumToJsonValue(packingLineObjectEnum);
            if (obj is PackingLineValues.ObjectEnum packingLineValuesObjectEnum)
                return PackingLineValues.ObjectEnumToJsonValue(packingLineValuesObjectEnum);
            if (obj is PackingLineValues.FieldEnum packingLineValuesFieldEnum)
                return PackingLineValues.FieldEnumToJsonValue(packingLineValuesFieldEnum);
            if (obj is PackingList.ObjectEnum packingListObjectEnum)
                return PackingList.ObjectEnumToJsonValue(packingListObjectEnum);
            if (obj is PackingListList.ObjectEnum packingListListObjectEnum)
                return PackingListList.ObjectEnumToJsonValue(packingListListObjectEnum);
            if (obj is Pallet.ObjectEnum palletObjectEnum)
                return Pallet.ObjectEnumToJsonValue(palletObjectEnum);
            if (obj is PendingShipment.ObjectEnum pendingShipmentObjectEnum)
                return PendingShipment.ObjectEnumToJsonValue(pendingShipmentObjectEnum);
            if (obj is PendingShipment.ReasonEnum pendingShipmentReasonEnum)
                return PendingShipment.ReasonEnumToJsonValue(pendingShipmentReasonEnum);
            if (obj is PendingShipment.TransportTypeEnum pendingShipmentTransportTypeEnum)
                return PendingShipment.TransportTypeEnumToJsonValue(pendingShipmentTransportTypeEnum);
            if (obj is PendingShipmentList.ObjectEnum pendingShipmentListObjectEnum)
                return PendingShipmentList.ObjectEnumToJsonValue(pendingShipmentListObjectEnum);
            if (obj is Preallocation.ObjectEnum preallocationObjectEnum)
                return Preallocation.ObjectEnumToJsonValue(preallocationObjectEnum);
            if (obj is PreallocationList.ObjectEnum preallocationListObjectEnum)
                return PreallocationList.ObjectEnumToJsonValue(preallocationListObjectEnum);
            if (obj is Product.ObjectEnum productObjectEnum)
                return Product.ObjectEnumToJsonValue(productObjectEnum);
            if (obj is Product.WildcardAttributesEnum productWildcardAttributesEnum)
                return Product.WildcardAttributesEnumToJsonValue(productWildcardAttributesEnum);
            if (obj is ProductList.ObjectEnum productListObjectEnum)
                return ProductList.ObjectEnumToJsonValue(productListObjectEnum);
            if (obj is ProductSupplierReferencesInner.StatusEnum productSupplierReferencesInnerStatusEnum)
                return ProductSupplierReferencesInner.StatusEnumToJsonValue(productSupplierReferencesInnerStatusEnum);
            if (obj is PurchaseOrder.ObjectEnum purchaseOrderObjectEnum)
                return PurchaseOrder.ObjectEnumToJsonValue(purchaseOrderObjectEnum);
            if (obj is PurchaseOrder.StatusEnum purchaseOrderStatusEnum)
                return PurchaseOrder.StatusEnumToJsonValue(purchaseOrderStatusEnum);
            if (obj is PurchaseOrderLinesInner.StatusEnum purchaseOrderLinesInnerStatusEnum)
                return PurchaseOrderLinesInner.StatusEnumToJsonValue(purchaseOrderLinesInnerStatusEnum);
            if (obj is PurchaseOrderList.ObjectEnum purchaseOrderListObjectEnum)
                return PurchaseOrderList.ObjectEnumToJsonValue(purchaseOrderListObjectEnum);
            if (obj is RecordErpEntryRequestChecksInner.ResultEnum recordErpEntryRequestChecksInnerResultEnum)
                return RecordErpEntryRequestChecksInner.ResultEnumToJsonValue(recordErpEntryRequestChecksInnerResultEnum);
            if (obj is ReleaseHeldEmail200Response.ObjectEnum releaseHeldEmail200ResponseObjectEnum)
                return ReleaseHeldEmail200Response.ObjectEnumToJsonValue(releaseHeldEmail200ResponseObjectEnum);
            if (obj is ReplaceDocument201Response.ObjectEnum replaceDocument201ResponseObjectEnum)
                return ReplaceDocument201Response.ObjectEnumToJsonValue(replaceDocument201ResponseObjectEnum);
            if (obj is ReplaceDocument201Response.TypeEnum replaceDocument201ResponseTypeEnum)
                return ReplaceDocument201Response.TypeEnumToJsonValue(replaceDocument201ResponseTypeEnum);
            if (obj is ReplaceDocument201Response.SourceEnum replaceDocument201ResponseSourceEnum)
                return ReplaceDocument201Response.SourceEnumToJsonValue(replaceDocument201ResponseSourceEnum);
            if (obj is ReplaceDocument201Response.ParseStatusEnum replaceDocument201ResponseParseStatusEnum)
                return ReplaceDocument201Response.ParseStatusEnumToJsonValue(replaceDocument201ResponseParseStatusEnum);
            if (obj is ReplaceDocument201Response.RelevanceEnum replaceDocument201ResponseRelevanceEnum)
                return ReplaceDocument201Response.RelevanceEnumToJsonValue(replaceDocument201ResponseRelevanceEnum);
            if (obj is ReportErpImportFailedRequestErrorsInner.CodeEnum reportErpImportFailedRequestErrorsInnerCodeEnum)
                return ReportErpImportFailedRequestErrorsInner.CodeEnumToJsonValue(reportErpImportFailedRequestErrorsInnerCodeEnum);
            if (obj is RequestDocumentCorrectionRequest.CategoryEnum requestDocumentCorrectionRequestCategoryEnum)
                return RequestDocumentCorrectionRequest.CategoryEnumToJsonValue(requestDocumentCorrectionRequestCategoryEnum);
            if (obj is SandboxChecklist.ObjectEnum sandboxChecklistObjectEnum)
                return SandboxChecklist.ObjectEnumToJsonValue(sandboxChecklistObjectEnum);
            if (obj is SandboxSimulation.ObjectEnum sandboxSimulationObjectEnum)
                return SandboxSimulation.ObjectEnumToJsonValue(sandboxSimulationObjectEnum);
            if (obj is SandboxSimulation.TypeEnum sandboxSimulationTypeEnum)
                return SandboxSimulation.TypeEnumToJsonValue(sandboxSimulationTypeEnum);
            if (obj is SavedView.ObjectEnum savedViewObjectEnum)
                return SavedView.ObjectEnumToJsonValue(savedViewObjectEnum);
            if (obj is SavedView.PageEnum savedViewPageEnum)
                return SavedView.PageEnumToJsonValue(savedViewPageEnum);
            if (obj is SavedViewList.ObjectEnum savedViewListObjectEnum)
                return SavedViewList.ObjectEnumToJsonValue(savedViewListObjectEnum);
            if (obj is SendClaimNotice200Response.ObjectEnum sendClaimNotice200ResponseObjectEnum)
                return SendClaimNotice200Response.ObjectEnumToJsonValue(sendClaimNotice200ResponseObjectEnum);
            if (obj is SendWebhookTestEventRequest.TypeEnum sendWebhookTestEventRequestTypeEnum)
                return SendWebhookTestEventRequest.TypeEnumToJsonValue(sendWebhookTestEventRequestTypeEnum);
            if (obj is SetDocumentRelevanceRequest.RelevanceEnum setDocumentRelevanceRequestRelevanceEnum)
                return SetDocumentRelevanceRequest.RelevanceEnumToJsonValue(setDocumentRelevanceRequestRelevanceEnum);
            if (obj is SetPackingLineValuesRequest.FieldEnum setPackingLineValuesRequestFieldEnum)
                return SetPackingLineValuesRequest.FieldEnumToJsonValue(setPackingLineValuesRequestFieldEnum);
            if (obj is ShareLink.ObjectEnum shareLinkObjectEnum)
                return ShareLink.ObjectEnumToJsonValue(shareLinkObjectEnum);
            if (obj is ShareLink.AudienceEnum shareLinkAudienceEnum)
                return ShareLink.AudienceEnumToJsonValue(shareLinkAudienceEnum);
            if (obj is ShareLinkList.ObjectEnum shareLinkListObjectEnum)
                return ShareLinkList.ObjectEnumToJsonValue(shareLinkListObjectEnum);
            if (obj is Shipment.ObjectEnum shipmentObjectEnum)
                return Shipment.ObjectEnumToJsonValue(shipmentObjectEnum);
            if (obj is Shipment.ErpStatusEnum shipmentErpStatusEnum)
                return Shipment.ErpStatusEnumToJsonValue(shipmentErpStatusEnum);
            if (obj is Shipment.StatusEnum shipmentStatusEnum)
                return Shipment.StatusEnumToJsonValue(shipmentStatusEnum);
            if (obj is Shipment.TransportReferenceTypeEnum shipmentTransportReferenceTypeEnum)
                return Shipment.TransportReferenceTypeEnumToJsonValue(shipmentTransportReferenceTypeEnum);
            if (obj is Shipment.TransportTypeEnum shipmentTransportTypeEnum)
                return Shipment.TransportTypeEnumToJsonValue(shipmentTransportTypeEnum);
            if (obj is Shipment.LoadTypeEnum shipmentLoadTypeEnum)
                return Shipment.LoadTypeEnumToJsonValue(shipmentLoadTypeEnum);
            if (obj is Shipment.CargoTypeEnum shipmentCargoTypeEnum)
                return Shipment.CargoTypeEnumToJsonValue(shipmentCargoTypeEnum);
            if (obj is Shipment.DealTypeEnum shipmentDealTypeEnum)
                return Shipment.DealTypeEnumToJsonValue(shipmentDealTypeEnum);
            if (obj is Shipment.DealTypeSourceEnum shipmentDealTypeSourceEnum)
                return Shipment.DealTypeSourceEnumToJsonValue(shipmentDealTypeSourceEnum);
            if (obj is ShipmentCheck.ObjectEnum shipmentCheckObjectEnum)
                return ShipmentCheck.ObjectEnumToJsonValue(shipmentCheckObjectEnum);
            if (obj is ShipmentCheck.StatusEnum shipmentCheckStatusEnum)
                return ShipmentCheck.StatusEnumToJsonValue(shipmentCheckStatusEnum);
            if (obj is ShipmentCheck.CategoryEnum shipmentCheckCategoryEnum)
                return ShipmentCheck.CategoryEnumToJsonValue(shipmentCheckCategoryEnum);
            if (obj is ShipmentCheckList.ObjectEnum shipmentCheckListObjectEnum)
                return ShipmentCheckList.ObjectEnumToJsonValue(shipmentCheckListObjectEnum);
            if (obj is ShipmentConfirmationRevokedRequestDataErp.ReviewStatusEnum shipmentConfirmationRevokedRequestDataErpReviewStatusEnum)
                return ShipmentConfirmationRevokedRequestDataErp.ReviewStatusEnumToJsonValue(shipmentConfirmationRevokedRequestDataErpReviewStatusEnum);
            if (obj is ShipmentConfirmationRevokedRequestDataErp.PreviousReviewStatusEnum shipmentConfirmationRevokedRequestDataErpPreviousReviewStatusEnum)
                return ShipmentConfirmationRevokedRequestDataErp.PreviousReviewStatusEnumToJsonValue(shipmentConfirmationRevokedRequestDataErpPreviousReviewStatusEnum);
            if (obj is ShipmentConfirmationRevokedRequestDataErp.SignoffEnum shipmentConfirmationRevokedRequestDataErpSignoffEnum)
                return ShipmentConfirmationRevokedRequestDataErp.SignoffEnumToJsonValue(shipmentConfirmationRevokedRequestDataErpSignoffEnum);
            if (obj is ShipmentConfirmedRequestDataErp.ReviewStatusEnum shipmentConfirmedRequestDataErpReviewStatusEnum)
                return ShipmentConfirmedRequestDataErp.ReviewStatusEnumToJsonValue(shipmentConfirmedRequestDataErpReviewStatusEnum);
            if (obj is ShipmentConfirmedRequestDataErp.PreviousReviewStatusEnum shipmentConfirmedRequestDataErpPreviousReviewStatusEnum)
                return ShipmentConfirmedRequestDataErp.PreviousReviewStatusEnumToJsonValue(shipmentConfirmedRequestDataErpPreviousReviewStatusEnum);
            if (obj is ShipmentConfirmedRequestDataErp.SignoffEnum shipmentConfirmedRequestDataErpSignoffEnum)
                return ShipmentConfirmedRequestDataErp.SignoffEnumToJsonValue(shipmentConfirmedRequestDataErpSignoffEnum);
            if (obj is ShipmentCustomsHoldReleasedRequestDataCustomsHold.InspectionTypeEnum shipmentCustomsHoldReleasedRequestDataCustomsHoldInspectionTypeEnum)
                return ShipmentCustomsHoldReleasedRequestDataCustomsHold.InspectionTypeEnumToJsonValue(shipmentCustomsHoldReleasedRequestDataCustomsHoldInspectionTypeEnum);
            if (obj is ShipmentCustomsHoldRequestDataCustomsHold.InspectionTypeEnum shipmentCustomsHoldRequestDataCustomsHoldInspectionTypeEnum)
                return ShipmentCustomsHoldRequestDataCustomsHold.InspectionTypeEnumToJsonValue(shipmentCustomsHoldRequestDataCustomsHoldInspectionTypeEnum);
            if (obj is ShipmentErpChangedSinceExportRequestDataErp.ReviewStatusEnum shipmentErpChangedSinceExportRequestDataErpReviewStatusEnum)
                return ShipmentErpChangedSinceExportRequestDataErp.ReviewStatusEnumToJsonValue(shipmentErpChangedSinceExportRequestDataErpReviewStatusEnum);
            if (obj is ShipmentErpChangedSinceExportRequestDataErp.PreviousReviewStatusEnum shipmentErpChangedSinceExportRequestDataErpPreviousReviewStatusEnum)
                return ShipmentErpChangedSinceExportRequestDataErp.PreviousReviewStatusEnumToJsonValue(shipmentErpChangedSinceExportRequestDataErpPreviousReviewStatusEnum);
            if (obj is ShipmentErpReadyRequestDataErp.ReviewStatusEnum shipmentErpReadyRequestDataErpReviewStatusEnum)
                return ShipmentErpReadyRequestDataErp.ReviewStatusEnumToJsonValue(shipmentErpReadyRequestDataErpReviewStatusEnum);
            if (obj is ShipmentErpReadyRequestDataErp.PreviousReviewStatusEnum shipmentErpReadyRequestDataErpPreviousReviewStatusEnum)
                return ShipmentErpReadyRequestDataErp.PreviousReviewStatusEnumToJsonValue(shipmentErpReadyRequestDataErpPreviousReviewStatusEnum);
            if (obj is ShipmentFeedRow.StatusEnum shipmentFeedRowStatusEnum)
                return ShipmentFeedRow.StatusEnumToJsonValue(shipmentFeedRowStatusEnum);
            if (obj is ShipmentFeedRow.TransportTypeEnum shipmentFeedRowTransportTypeEnum)
                return ShipmentFeedRow.TransportTypeEnumToJsonValue(shipmentFeedRowTransportTypeEnum);
            if (obj is ShipmentFeedRow.LoadTypeEnum shipmentFeedRowLoadTypeEnum)
                return ShipmentFeedRow.LoadTypeEnumToJsonValue(shipmentFeedRowLoadTypeEnum);
            if (obj is ShipmentGgn.ObjectEnum shipmentGgnObjectEnum)
                return ShipmentGgn.ObjectEnumToJsonValue(shipmentGgnObjectEnum);
            if (obj is ShipmentLabels.ObjectEnum shipmentLabelsObjectEnum)
                return ShipmentLabels.ObjectEnumToJsonValue(shipmentLabelsObjectEnum);
            if (obj is ShipmentLeg.ObjectEnum shipmentLegObjectEnum)
                return ShipmentLeg.ObjectEnumToJsonValue(shipmentLegObjectEnum);
            if (obj is ShipmentLeg.TransportTypeEnum shipmentLegTransportTypeEnum)
                return ShipmentLeg.TransportTypeEnumToJsonValue(shipmentLegTransportTypeEnum);
            if (obj is ShipmentList.ObjectEnum shipmentListObjectEnum)
                return ShipmentList.ObjectEnumToJsonValue(shipmentListObjectEnum);
            if (obj is ShipmentMap.ObjectEnum shipmentMapObjectEnum)
                return ShipmentMap.ObjectEnumToJsonValue(shipmentMapObjectEnum);
            if (obj is ShipmentMessage.ObjectEnum shipmentMessageObjectEnum)
                return ShipmentMessage.ObjectEnumToJsonValue(shipmentMessageObjectEnum);
            if (obj is ShipmentMessage.CategoryEnum shipmentMessageCategoryEnum)
                return ShipmentMessage.CategoryEnumToJsonValue(shipmentMessageCategoryEnum);
            if (obj is ShipmentMessage.UrgencyEnum shipmentMessageUrgencyEnum)
                return ShipmentMessage.UrgencyEnumToJsonValue(shipmentMessageUrgencyEnum);
            if (obj is ShipmentMessage.SuggestedStatusEnum shipmentMessageSuggestedStatusEnum)
                return ShipmentMessage.SuggestedStatusEnumToJsonValue(shipmentMessageSuggestedStatusEnum);
            if (obj is ShipmentMessageList.ObjectEnum shipmentMessageListObjectEnum)
                return ShipmentMessageList.ObjectEnumToJsonValue(shipmentMessageListObjectEnum);
            if (obj is ShipmentNotes.ObjectEnum shipmentNotesObjectEnum)
                return ShipmentNotes.ObjectEnumToJsonValue(shipmentNotesObjectEnum);
            if (obj is ShipmentTracking.StateEnum shipmentTrackingStateEnum)
                return ShipmentTracking.StateEnumToJsonValue(shipmentTrackingStateEnum);
            if (obj is ShipmentTracking.UnavailableReasonEnum shipmentTrackingUnavailableReasonEnum)
                return ShipmentTracking.UnavailableReasonEnumToJsonValue(shipmentTrackingUnavailableReasonEnum);
            if (obj is ShipmentTracking.HaltedReasonEnum shipmentTrackingHaltedReasonEnum)
                return ShipmentTracking.HaltedReasonEnumToJsonValue(shipmentTrackingHaltedReasonEnum);
            if (obj is ShipmentUpdate.ObjectEnum shipmentUpdateObjectEnum)
                return ShipmentUpdate.ObjectEnumToJsonValue(shipmentUpdateObjectEnum);
            if (obj is ShipmentWarehouse.SourceEnum shipmentWarehouseSourceEnum)
                return ShipmentWarehouse.SourceEnumToJsonValue(shipmentWarehouseSourceEnum);
            if (obj is SimulateShipmentEventRequest.TypeEnum simulateShipmentEventRequestTypeEnum)
                return SimulateShipmentEventRequest.TypeEnumToJsonValue(simulateShipmentEventRequestTypeEnum);
            if (obj is SnoozeAlertRequest.DaysEnum snoozeAlertRequestDaysEnum)
                return SnoozeAlertRequest.DaysEnumToJsonValue(snoozeAlertRequestDaysEnum).ToString();
            if (obj is StartShipmentTracking200Response.ObjectEnum startShipmentTracking200ResponseObjectEnum)
                return StartShipmentTracking200Response.ObjectEnumToJsonValue(startShipmentTracking200ResponseObjectEnum);
            if (obj is StartShipmentTracking200Response.ErpStatusEnum startShipmentTracking200ResponseErpStatusEnum)
                return StartShipmentTracking200Response.ErpStatusEnumToJsonValue(startShipmentTracking200ResponseErpStatusEnum);
            if (obj is StartShipmentTracking200Response.StatusEnum startShipmentTracking200ResponseStatusEnum)
                return StartShipmentTracking200Response.StatusEnumToJsonValue(startShipmentTracking200ResponseStatusEnum);
            if (obj is StartShipmentTracking200Response.TransportReferenceTypeEnum startShipmentTracking200ResponseTransportReferenceTypeEnum)
                return StartShipmentTracking200Response.TransportReferenceTypeEnumToJsonValue(startShipmentTracking200ResponseTransportReferenceTypeEnum);
            if (obj is StartShipmentTracking200Response.TransportTypeEnum startShipmentTracking200ResponseTransportTypeEnum)
                return StartShipmentTracking200Response.TransportTypeEnumToJsonValue(startShipmentTracking200ResponseTransportTypeEnum);
            if (obj is StartShipmentTracking200Response.LoadTypeEnum startShipmentTracking200ResponseLoadTypeEnum)
                return StartShipmentTracking200Response.LoadTypeEnumToJsonValue(startShipmentTracking200ResponseLoadTypeEnum);
            if (obj is StartShipmentTracking200Response.CargoTypeEnum startShipmentTracking200ResponseCargoTypeEnum)
                return StartShipmentTracking200Response.CargoTypeEnumToJsonValue(startShipmentTracking200ResponseCargoTypeEnum);
            if (obj is StartShipmentTracking200Response.DealTypeEnum startShipmentTracking200ResponseDealTypeEnum)
                return StartShipmentTracking200Response.DealTypeEnumToJsonValue(startShipmentTracking200ResponseDealTypeEnum);
            if (obj is StartShipmentTracking200Response.DealTypeSourceEnum startShipmentTracking200ResponseDealTypeSourceEnum)
                return StartShipmentTracking200Response.DealTypeSourceEnumToJsonValue(startShipmentTracking200ResponseDealTypeSourceEnum);
            if (obj is Timeline.ObjectEnum timelineObjectEnum)
                return Timeline.ObjectEnumToJsonValue(timelineObjectEnum);
            if (obj is TrackShipment200Response.ObjectEnum trackShipment200ResponseObjectEnum)
                return TrackShipment200Response.ObjectEnumToJsonValue(trackShipment200ResponseObjectEnum);
            if (obj is TrackShipment200Response.ErpStatusEnum trackShipment200ResponseErpStatusEnum)
                return TrackShipment200Response.ErpStatusEnumToJsonValue(trackShipment200ResponseErpStatusEnum);
            if (obj is TrackShipment200Response.StatusEnum trackShipment200ResponseStatusEnum)
                return TrackShipment200Response.StatusEnumToJsonValue(trackShipment200ResponseStatusEnum);
            if (obj is TrackShipment200Response.TransportReferenceTypeEnum trackShipment200ResponseTransportReferenceTypeEnum)
                return TrackShipment200Response.TransportReferenceTypeEnumToJsonValue(trackShipment200ResponseTransportReferenceTypeEnum);
            if (obj is TrackShipment200Response.TransportTypeEnum trackShipment200ResponseTransportTypeEnum)
                return TrackShipment200Response.TransportTypeEnumToJsonValue(trackShipment200ResponseTransportTypeEnum);
            if (obj is TrackShipment200Response.LoadTypeEnum trackShipment200ResponseLoadTypeEnum)
                return TrackShipment200Response.LoadTypeEnumToJsonValue(trackShipment200ResponseLoadTypeEnum);
            if (obj is TrackShipment200Response.CargoTypeEnum trackShipment200ResponseCargoTypeEnum)
                return TrackShipment200Response.CargoTypeEnumToJsonValue(trackShipment200ResponseCargoTypeEnum);
            if (obj is TrackShipment200Response.DealTypeEnum trackShipment200ResponseDealTypeEnum)
                return TrackShipment200Response.DealTypeEnumToJsonValue(trackShipment200ResponseDealTypeEnum);
            if (obj is TrackShipment200Response.DealTypeSourceEnum trackShipment200ResponseDealTypeSourceEnum)
                return TrackShipment200Response.DealTypeSourceEnumToJsonValue(trackShipment200ResponseDealTypeSourceEnum);
            if (obj is TrackingEvent.ObjectEnum trackingEventObjectEnum)
                return TrackingEvent.ObjectEnumToJsonValue(trackingEventObjectEnum);
            if (obj is TrackingEvent.MilestoneEnum trackingEventMilestoneEnum)
                return TrackingEvent.MilestoneEnumToJsonValue(trackingEventMilestoneEnum);
            if (obj is TrackingRefresh.ObjectEnum trackingRefreshObjectEnum)
                return TrackingRefresh.ObjectEnumToJsonValue(trackingRefreshObjectEnum);
            if (obj is TrackingRefresh.StatusEnum trackingRefreshStatusEnum)
                return TrackingRefresh.StatusEnumToJsonValue(trackingRefreshStatusEnum);
            if (obj is UpdateCompanyRequest.RolesEnum updateCompanyRequestRolesEnum)
                return UpdateCompanyRequest.RolesEnumToJsonValue(updateCompanyRequestRolesEnum);
            if (obj is UpdateCompanyRequest.DefaultDealTypeEnum updateCompanyRequestDefaultDealTypeEnum)
                return UpdateCompanyRequest.DefaultDealTypeEnumToJsonValue(updateCompanyRequestDefaultDealTypeEnum);
            if (obj is UpdateExpectedShipmentRequest.PriceBasisEnum updateExpectedShipmentRequestPriceBasisEnum)
                return UpdateExpectedShipmentRequest.PriceBasisEnumToJsonValue(updateExpectedShipmentRequestPriceBasisEnum);
            if (obj is UpdatePackingLine200Response.ObjectEnum updatePackingLine200ResponseObjectEnum)
                return UpdatePackingLine200Response.ObjectEnumToJsonValue(updatePackingLine200ResponseObjectEnum);
            if (obj is UpdatePreallocationRequest.PriceBasisEnum updatePreallocationRequestPriceBasisEnum)
                return UpdatePreallocationRequest.PriceBasisEnumToJsonValue(updatePreallocationRequestPriceBasisEnum);
            if (obj is UpdateShipmentFreeTime200Response.ObjectEnum updateShipmentFreeTime200ResponseObjectEnum)
                return UpdateShipmentFreeTime200Response.ObjectEnumToJsonValue(updateShipmentFreeTime200ResponseObjectEnum);
            if (obj is UpdateShipmentFreeTimeRequest.BasisEnum updateShipmentFreeTimeRequestBasisEnum)
                return UpdateShipmentFreeTimeRequest.BasisEnumToJsonValue(updateShipmentFreeTimeRequestBasisEnum);
            if (obj is UpdateShipmentRequest.LoadTypeEnum updateShipmentRequestLoadTypeEnum)
                return UpdateShipmentRequest.LoadTypeEnumToJsonValue(updateShipmentRequestLoadTypeEnum);
            if (obj is UpdateShipmentRequest.DealTypeEnum updateShipmentRequestDealTypeEnum)
                return UpdateShipmentRequest.DealTypeEnumToJsonValue(updateShipmentRequestDealTypeEnum);
            if (obj is VesselTracking.ObjectEnum vesselTrackingObjectEnum)
                return VesselTracking.ObjectEnumToJsonValue(vesselTrackingObjectEnum);
            if (obj is VesselTracking.StatusEnum vesselTrackingStatusEnum)
                return VesselTracking.StatusEnumToJsonValue(vesselTrackingStatusEnum);
            if (obj is VesselTracking.LoadingConfirmedByEnum vesselTrackingLoadingConfirmedByEnum)
                return VesselTracking.LoadingConfirmedByEnumToJsonValue(vesselTrackingLoadingConfirmedByEnum);
            if (obj is VesselTracking.StoppedReasonEnum vesselTrackingStoppedReasonEnum)
                return VesselTracking.StoppedReasonEnumToJsonValue(vesselTrackingStoppedReasonEnum);
            if (obj is Warehouse.ObjectEnum warehouseObjectEnum)
                return Warehouse.ObjectEnumToJsonValue(warehouseObjectEnum);
            if (obj is Warehouse.OpenDaysEnum warehouseOpenDaysEnum)
                return Warehouse.OpenDaysEnumToJsonValue(warehouseOpenDaysEnum);
            if (obj is Warehouse.UnloadingModeEnum warehouseUnloadingModeEnum)
                return Warehouse.UnloadingModeEnumToJsonValue(warehouseUnloadingModeEnum);
            if (obj is WarehouseClosure.ObjectEnum warehouseClosureObjectEnum)
                return WarehouseClosure.ObjectEnumToJsonValue(warehouseClosureObjectEnum);
            if (obj is WarehouseClosureList.ObjectEnum warehouseClosureListObjectEnum)
                return WarehouseClosureList.ObjectEnumToJsonValue(warehouseClosureListObjectEnum);
            if (obj is WarehouseDeliveryDay.WeekdayEnum warehouseDeliveryDayWeekdayEnum)
                return WarehouseDeliveryDay.WeekdayEnumToJsonValue(warehouseDeliveryDayWeekdayEnum);
            if (obj is WarehouseDeliveryDay.ReasonEnum warehouseDeliveryDayReasonEnum)
                return WarehouseDeliveryDay.ReasonEnumToJsonValue(warehouseDeliveryDayReasonEnum);
            if (obj is WarehouseDeliveryDays.ObjectEnum warehouseDeliveryDaysObjectEnum)
                return WarehouseDeliveryDays.ObjectEnumToJsonValue(warehouseDeliveryDaysObjectEnum);
            if (obj is WarehouseList.ObjectEnum warehouseListObjectEnum)
                return WarehouseList.ObjectEnumToJsonValue(warehouseListObjectEnum);
            if (obj is WebhookDelivery.ObjectEnum webhookDeliveryObjectEnum)
                return WebhookDelivery.ObjectEnumToJsonValue(webhookDeliveryObjectEnum);
            if (obj is WebhookDelivery.StatusEnum webhookDeliveryStatusEnum)
                return WebhookDelivery.StatusEnumToJsonValue(webhookDeliveryStatusEnum);
            if (obj is WebhookDeliveryList.ObjectEnum webhookDeliveryListObjectEnum)
                return WebhookDeliveryList.ObjectEnumToJsonValue(webhookDeliveryListObjectEnum);
            if (obj is WebhookEndpoint.ObjectEnum webhookEndpointObjectEnum)
                return WebhookEndpoint.ObjectEnumToJsonValue(webhookEndpointObjectEnum);
            if (obj is WebhookEndpoint.StatusEnum webhookEndpointStatusEnum)
                return WebhookEndpoint.StatusEnumToJsonValue(webhookEndpointStatusEnum);
            if (obj is WebhookEndpoint.DisabledReasonEnum webhookEndpointDisabledReasonEnum)
                return WebhookEndpoint.DisabledReasonEnumToJsonValue(webhookEndpointDisabledReasonEnum);
            if (obj is WebhookEndpointList.ObjectEnum webhookEndpointListObjectEnum)
                return WebhookEndpointList.ObjectEnumToJsonValue(webhookEndpointListObjectEnum);
            if (obj is ICollection collection)
            {
                List<string?> entries = new();
                foreach (var entry in collection)
                    entries.Add(ParameterToString(entry));
                return string.Join(",", entries);
            }

            return Convert.ToString(obj, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// URL encode a string
        /// Credit/Ref: https://github.com/restsharp/RestSharp/blob/master/RestSharp/Extensions/StringExtensions.cs#L50
        /// </summary>
        /// <param name="input">string to be URL encoded</param>
        /// <returns>Byte array</returns>
        public static string UrlEncode(string input)
        {
            const int maxLength = 32766;

            if (input == null)
            {
                throw new ArgumentNullException("input");
            }

            if (input.Length <= maxLength)
            {
                return Uri.EscapeDataString(input);
            }

            StringBuilder sb = new StringBuilder(input.Length * 2);
            int index = 0;

            while (index < input.Length)
            {
                int length = Math.Min(input.Length - index, maxLength);
                string subString = input.Substring(index, length);

                sb.Append(Uri.EscapeDataString(subString));
                index += subString.Length;
            }

            return sb.ToString();
        }

        /// <summary>
        /// Encode string in base64 format.
        /// </summary>
        /// <param name="text">string to be encoded.</param>
        /// <returns>Encoded string.</returns>
        public static string Base64Encode(string text)
        {
            return Convert.ToBase64String(global::System.Text.Encoding.UTF8.GetBytes(text));
        }

        /// <summary>
        /// Convert stream to byte array
        /// </summary>
        /// <param name="inputStream">Input stream to be converted</param>
        /// <returns>Byte array</returns>
        public static byte[] ReadAsBytes(Stream inputStream)
        {
            using (var ms = new MemoryStream())
            {
                inputStream.CopyTo(ms);
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Select the Content-Type header's value from the given content-type array:
        /// if JSON type exists in the given array, use it;
        /// otherwise use the first one defined in 'consumes'
        /// </summary>
        /// <param name="contentTypes">The Content-Type array to select from.</param>
        /// <returns>The Content-Type header to use.</returns>
        public static string? SelectHeaderContentType(string[] contentTypes)
        {
            if (contentTypes.Length == 0)
                return null;

            foreach (var contentType in contentTypes)
            {
                if (IsJsonMime(contentType))
                    return contentType;
            }

            return contentTypes[0]; // use the first content type specified in 'consumes'
        }

        /// <summary>
        /// Select the Accept header's value from the given accepts array:
        /// if JSON exists in the given array, use it;
        /// otherwise use all of them (joining into a string)
        /// </summary>
        /// <param name="accepts">The accepts array to select from.</param>
        /// <returns>The Accept header to use.</returns>
        public static string? SelectHeaderAccept(string[] accepts)
        {
            if (accepts.Length == 0)
                return null;

            if (accepts.Contains("application/json", StringComparer.OrdinalIgnoreCase))
                return "application/json";

            return string.Join(",", accepts);
        }

        

        /// <summary>
        /// Select the Accept header's value from the given accepts array:
        /// if JSON exists in the given array, use it;
        /// otherwise use all of them.
        /// </summary>
        /// <param name="accepts">The accepts array to select from.</param>
        /// <returns>The Accept header values to use.</returns>
        public static IEnumerable<MediaTypeWithQualityHeaderValue> SelectHeaderAcceptArray(string[] accepts)
        {
            if (accepts.Length == 0)
                    return [];

            if (accepts.Contains("application/json", StringComparer.OrdinalIgnoreCase))
                    return [MediaTypeWithQualityHeaderValue.Parse("application/json")];

            return accepts.Select(MediaTypeWithQualityHeaderValue.Parse);
        }

        /// <summary>
        /// Provides a case-insensitive check that a provided content type is a known JSON-like content type.
        /// </summary>
        [GeneratedRegex("(?i)^(application/json|[^;/ \t]+/[^;/ \t]+[+]json)[ \t]*(;.*)?$")]
        private static partial Regex JsonRegex();

        /// <summary>
        /// Check if the given MIME is a JSON MIME.
        /// JSON MIME examples:
        ///    application/json
        ///    application/json; charset=UTF8
        ///    APPLICATION/JSON
        ///    application/vnd.company+json
        /// </summary>
        /// <param name="mime">MIME</param>
        /// <returns>Returns True if MIME type is json.</returns>
        public static bool IsJsonMime(string mime)
        {
            if (string.IsNullOrWhiteSpace(mime)) return false;

            return JsonRegex().IsMatch(mime) || mime.Equals("application/json-patch+json");
        }

        /// <summary>
        /// Get the discriminator
        /// </summary>
        /// <param name="utf8JsonReader"></param>
        /// <param name="discriminator"></param>
        /// <returns></returns>
        /// <exception cref="JsonException"></exception>
        public static string? GetDiscriminator(Utf8JsonReader utf8JsonReader, string discriminator)
        {
            int currentDepth = utf8JsonReader.CurrentDepth;

            if (utf8JsonReader.TokenType != JsonTokenType.StartObject && utf8JsonReader.TokenType != JsonTokenType.StartArray)
                throw new JsonException();

            JsonTokenType startingTokenType = utf8JsonReader.TokenType;

            while (utf8JsonReader.Read())
            {
                if (startingTokenType == JsonTokenType.StartObject && utf8JsonReader.TokenType == JsonTokenType.EndObject && currentDepth == utf8JsonReader.CurrentDepth)
                    break;

                if (startingTokenType == JsonTokenType.StartArray && utf8JsonReader.TokenType == JsonTokenType.EndArray && currentDepth == utf8JsonReader.CurrentDepth)
                    break;

                if (utf8JsonReader.TokenType == JsonTokenType.PropertyName && currentDepth == utf8JsonReader.CurrentDepth - 1)
                {
                    string? localVarJsonPropertyName = utf8JsonReader.GetString();
                    utf8JsonReader.Read();

                    if (localVarJsonPropertyName != null && localVarJsonPropertyName.Equals(discriminator))
                        return GetDiscriminatorValue(utf8JsonReader, discriminator);
                }
            }

            throw new JsonException("The specified discriminator was not found.");
        }

        internal static string? GetDiscriminatorValue(Utf8JsonReader utf8JsonReader, string discriminator)
        {
            if (utf8JsonReader.TokenType != JsonTokenType.String)
                throw new JsonException($"The discriminator property '{discriminator}' must contain a JSON string, but found {utf8JsonReader.TokenType}.");

            return utf8JsonReader.GetString();
        }

        /// <summary>
        /// Determines if the provided header is a content header
        /// </summary>
        /// <param name="header">The header to check</param>
        /// <returns>True if a content header; False otherwise</returns>
        public static bool IsContentHeader(string header)
        {
            return ContentHeaders.Contains(header.ToLowerInvariant());
        }

        /// <summary>
        /// The collection of content headers as per
        /// https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpcontent.headers
        /// </summary>
        private static readonly string[] ContentHeaders = new String[] 
        {
            "allow",
            "content-encoding",
            "content-disposition",
            "content-language",
            "content-length",
            "content-location",
            "content-md5",
            "content-range",
            "content-type",
            "expires",
            "last-modified"
        };

        /// <summary>
        /// The base path of the API
        /// </summary>
        public const string BASE_ADDRESS = "https://trackberry.com/api/v1";

        /// <summary>
        /// The scheme of the API
        /// </summary>
        public const string SCHEME = "https";

        /// <summary>
        /// The context path of the API
        /// </summary>
        public const string CONTEXT_PATH = "/api/v1";

        /// <summary>
        /// The host of the API
        /// </summary>
        public const string HOST = "trackberry.com";

        /// <summary>
        /// The format to use for DateTime serialization
        /// </summary>
        public const string ISO8601_DATETIME_FORMAT = "o";
    }
}
