using System.Globalization;
using Trackberry;
using Trackberry.Client;
using Trackberry.Model;

namespace ErpWorkerExample;

/// <summary>What happened to one shipment in a work poll.</summary>
public enum Outcome
{
    /// <summary>Handled: do not look at this version of the shipment again.</summary>
    Done,
    /// <summary>Not ready yet. It comes back with a new updated_at, so it does not hold the cursor.</summary>
    Waiting,
    /// <summary>Failed for now. Look again next pass, and keep the cursor where it is until then.</summary>
    Retry,
}

/// <summary>What <c>erp_export</c> told us.</summary>
public enum ExportResult { Exported, ChangedSinceExport, NotReady, UnknownVersion }

/// <summary>
/// The sync loop between Trackberry and an ERP: a work poll that imports what is ready or changed,
/// and a dates poll that keeps the dates of what was exported up to date. Everything about the ERP
/// goes through <see cref="IErp"/>.
/// </summary>
public sealed class ErpWorker
{
    // Windows overlap by this much: updated_after is "a little before" the last poll, because a
    // shipment can become visible a moment after its updated_at.
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    private readonly TrackberryClient _trackberry;
    private readonly IErp _erp;
    private readonly StateStore _store;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Action<string> _log;
    private readonly WorkerState _state;

    public ErpWorker(TrackberryClient trackberry, IErp erp, StateStore store, Func<DateTimeOffset> clock, Action<string>? log = null)
    {
        _trackberry = trackberry;
        _erp = erp;
        _store = store;
        _clock = clock;
        _log = log ?? Console.WriteLine;
        _state = store.Load();
    }

    public WorkerState State => _state;

    /// <summary>
    /// One pass of the work poll. Returns true when it finished, false when it stopped on a
    /// rate limit, a 5xx or a network failure (the next pass tries again). A bad token throws.
    /// </summary>
    public async Task<bool> WorkPollAsync(CancellationToken cancellationToken = default)
    {
        // Taken BEFORE the first request: a shipment that changes while we list is then
        // inside the next window, not lost between the two.
        var startedAt = _clock();

        // First run: remember where the dates poll starts, before anything else can fail.
        if (_state.DatesCursor is null)
        {
            _state.DatesCursor = startedAt;
            _store.Save(_state);
        }

        var holdCursor = false;
        try
        {
            await foreach (var shipment in ListAsync(new List<string> { "ready", "changed_since_export" }, _state.WorkCursor, cancellationToken))
            {
                // Skip only when this very version was done. By id alone, a shipment that
                // changed since would never be imported again.
                if (_state.Seen.TryGetValue(shipment.Id, out var seen) && seen == shipment.UpdatedAt)
                    continue;

                var outcome = await ProcessSafelyAsync(shipment, cancellationToken);
                if (outcome == Outcome.Done)
                    _state.Seen[shipment.Id] = shipment.UpdatedAt;
                else if (outcome == Outcome.Retry)
                    holdCursor = true;
                _store.Save(_state);  // After each shipment: a crash loses little.
            }
        }
        catch (Exception e) when (IsTransient(e))
        {
            _log($"Stopped this pass: {Describe(e)}. Trying again at the next one.");
            return false;
        }

        if (!holdCursor)
        {
            _state.WorkCursor = startedAt;
            // Entries older than the window can never be listed again.
            var oldest = startedAt - Overlap;
            foreach (var id in _state.Seen.Where(entry => entry.Value < oldest).Select(entry => entry.Key).ToList())
                _state.Seen.Remove(id);
            _store.Save(_state);
        }
        return true;
    }

    /// <summary>One pass of the dates poll. Same return as <see cref="WorkPollAsync"/>.</summary>
    public async Task<bool> DatesPollAsync(CancellationToken cancellationToken = default)
    {
        var startedAt = _clock();
        _state.DatesCursor ??= startedAt;  // Nothing was imported by this worker before now.
        try
        {
            await foreach (var shipment in ListAsync(new List<string> { "exported" }, _state.DatesCursor, cancellationToken))
            {
                // A shipment someone else exported has no record here: not ours to touch.
                // This poll never calls erp_export: the dates are not part of the figures.
                if (_erp.Find(shipment.Id) is { } record && _erp.UpdateDates(record, shipment))
                    _log($"{shipment.Id}: dates updated");
            }
        }
        catch (Exception e) when (IsTransient(e))
        {
            _log($"Stopped this pass: {Describe(e)}. Trying again at the next one.");
            return false;
        }
        _state.DatesCursor = startedAt;
        _store.Save(_state);
        return true;
    }

    private IAsyncEnumerable<Shipment> ListAsync(List<string> erpStatus, DateTimeOffset? cursor, CancellationToken cancellationToken)
    {
        // No cursor, no updated_after: the first run imports everything waiting.
        Option<string> updatedAfter = default;
        if (cursor is { } at)
            updatedAfter = (at - Overlap).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);
        return _trackberry.ListAllAsync((after, ct) => _trackberry.Shipments.ListShipmentsAsync(
            erpStatus: erpStatus,
            updatedAfter: updatedAfter,
            limit: 100,
            startingAfter: after,
            cancellationToken: ct), cancellationToken);
    }

    // Errors about one shipment must not stop the others. What is left is fatal (a bad token)
    // or transient (rate limit, 5xx, network: the client already retried those), and handled by the caller.
    private async Task<Outcome> ProcessSafelyAsync(Shipment shipment, CancellationToken cancellationToken)
    {
        try
        {
            return await ProcessAsync(shipment, cancellationToken);
        }
        catch (NotFoundException e)
        {
            // Deleted or merged since the list. Never delete the ERP's record for it: a person decides.
            _log($"{shipment.Id}: gone from Trackberry ({Describe(e)})."
                + (_erp.Find(shipment.Id) is { } record ? $" The ERP still has {record.ErpReference}: someone should look at it." : ""));
            return Outcome.Done;
        }
        catch (TrackberryException e) when (IsPerShipment(e))
        {
            // Includes 400 invalid_packing_line and already_exported on the failure report: the figures
            // or the status moved meanwhile, so read again next pass.
            _log($"{shipment.Id}: {Describe(e)}");
            return Outcome.Retry;
        }
    }

    private async Task<Outcome> ProcessAsync(Shipment shipment, CancellationToken cancellationToken)
    {
        var record = _erp.Find(shipment.Id);
        if (record is { Recorded: false })
        {
            // The last run stopped between writing the record and telling Trackberry.
            // Send the version the record was written from, not a fresh read.
            switch (await ExportAsync(record, cancellationToken))
            {
                case ExportResult.Exported: return Outcome.Done;
                case ExportResult.NotReady: return Outcome.Waiting;
                // Changed or unknown version: carry on, read again and update.
            }
        }

        var consignment = (await _trackberry.Shipments.GetErpConsignmentAsync(shipment.Id, grouping: "pallet_lines", cancellationToken: cancellationToken)).Ok()!;
        if (consignment.ReviewStatus is not ("ready" or "changed_since_export"))
            return Outcome.Done;  // It moved on since the list.

        if (record is null && consignment.ReviewStatus == "changed_since_export")
        {
            // Trackberry says the ERP has it, the ERP says it does not. Creating it could make a duplicate.
            _log($"{shipment.Id}: Trackberry says it was exported, but the ERP has no record of it. Not creating it: a person decides.");
            return Outcome.Done;
        }

        var errors = _erp.Validate(shipment, consignment);
        if (errors.Count > 0)
        {
            // All of them in one call: a new report replaces the last one. Nothing is created: a
            // shipment is imported whole or not at all.
            var report = new ReportErpImportFailedRequest(errors.Take(500).Select(ToApiError).ToList());
            await _trackberry.ShipmentActions.ReportErpImportFailedAsync(shipment.Id, report, cancellationToken: cancellationToken);
            _log($"{shipment.Id}: {errors.Count} error(s) reported");
            return Outcome.Done;
        }

        record = record is null ? _erp.Create(shipment, consignment) : _erp.Update(record, shipment, consignment);
        switch (await ExportAsync(record, cancellationToken))
        {
            case ExportResult.Exported: return Outcome.Done;
            case ExportResult.UnknownVersion: return Outcome.Retry;
            // Corrected while importing: it is listed again with a new updated_at.
            // Not ready: it comes back once it is, and the record stays unrecorded until then.
            default: return Outcome.Waiting;
        }
    }

    private async Task<ExportResult> ExportAsync(ErpRecord record, CancellationToken cancellationToken)
    {
        if (record.FiguresVersion is null)
            return ExportResult.UnknownVersion;

        // No idempotencyKey of our own, and in particular none built from the shipment and the version:
        // Trackberry keeps the first answer to a key for 24 hours, errors included, so such a key would
        // keep replaying erp_not_ready after an admin confirmed the shipment, and would replay an old
        // success when the figures go A, B, A. erp_export is safe to repeat as it is, and the client
        // gives each call its own key for its own retries.
        var request = new RecordErpExportRequest(record.FiguresVersion) { ErpReference = record.ErpReference };
        try
        {
            var export = (await _trackberry.ShipmentActions.RecordErpExportAsync(record.ShipmentId, request, cancellationToken: cancellationToken)).Ok()!;
            // Any 200 means Trackberry recorded the import, even when the figures moved meanwhile.
            _erp.MarkRecorded(record);
            _log($"{record.ShipmentId}: {record.ErpReference} recorded, now {export.ReviewStatus}");
            return export.ReviewStatus == "changed_since_export" ? ExportResult.ChangedSinceExport : ExportResult.Exported;
        }
        catch (InvalidRequestException e) when (e.Code == "erp_not_ready")
        {
            _log($"{record.ShipmentId}: not ready yet ({e.Message})");
            return ExportResult.NotReady;
        }
        catch (InvalidRequestException e) when (e.Code is "unknown_figures_version" or "figures_version_required")
        {
            _log($"{record.ShipmentId}: figures version not accepted ({Describe(e)})");
            return ExportResult.UnknownVersion;
        }
    }

    private static ReportErpImportFailedRequestErrorsInner ToApiError(ErpError error) =>
        // Cast so that a null is sent as an explicit null, not left out.
        new(error.Code, Truncate(error.Message, 500), (string?)error.PackingLineId, default, (string?)error.ArticleCode, (string?)error.SubArticleCode);

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];

    // The client retried 429, 502, 503, 504, timeouts and connection failures already. It does NOT
    // retry a 500, which is one more reason to end the pass here and try again at the next one.
    private static bool IsTransient(Exception e) =>
        e is RateLimitException or HttpRequestException or TimeoutException or IOException
        || e is TrackberryException { StatusCode: >= System.Net.HttpStatusCode.InternalServerError };

    // A 4xx about this shipment. Not 401/403: retrying cannot fix a token, so those stop the worker.
    private static bool IsPerShipment(TrackberryException e) =>
        e is not (AuthenticationException or PermissionException or RateLimitException) && (int)e.StatusCode is >= 400 and < 500;

    private static string Describe(Exception e) => e is TrackberryException t
        ? $"{(int)t.StatusCode} {t.Code} {t.Message} (param {t.Param ?? "-"}, request {t.RequestId ?? "-"})"
        : $"{e.GetType().Name}: {e.Message}";
}
