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
    /// <summary>Not ready yet, or corrected while importing. Kept in State.Waiting and read by id again next pass; not a failure.</summary>
    Waiting,
    /// <summary>Failed for now. Kept in State.Waiting and read by id again next pass; the pass is not clean.</summary>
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
        _erp = new GuardedErp(erp);
        _store = store;
        _clock = clock;
        _log = log ?? Console.WriteLine;
        _state = store.Load();
    }

    public WorkerState State => _state;

    // What one pass has seen so far.
    private sealed class Pass
    {
        public bool Retried;              // Some shipment ended in Retry: the pass is not clean (--once exits 1).
        public int ApiDownInARow;         // Consecutive 5xx / timeouts / network errors.
        public HashSet<string> Visited = new();
    }

    /// <summary>
    /// One pass of the work poll. Returns true only when it finished and nothing needs another
    /// look; false when it was cut short or some shipment ended in Retry (the next pass tries
    /// again, and <c>--once</c> exits 1). A bad token and cancellation throw.
    /// </summary>
    public async Task<bool> WorkPollAsync(CancellationToken cancellationToken = default)
    {
        // Taken BEFORE the first request: a shipment that changes while we list is then
        // inside the next window, not lost between the two.
        var startedAt = _clock();
        var pass = new Pass();
        try
        {
            // First run: remember where the dates poll starts, before anything else can fail.
            if (_state.DatesCursor is null)
            {
                _state.DatesCursor = startedAt;
                Save();
            }

            if (!await VisitListedAsync(pass, cancellationToken) || !await VisitWaitingAsync(pass, cancellationToken))
                return false;

            // The pass finished, so the cursor moves even when a shipment ended in Retry: that one is in
            // State.Waiting (saved), and holding the cursor too would only make one permanent failure
            // grow every later list forever.
            _state.WorkCursor = startedAt;
            // Entries older than the window can never be listed again.
            var oldest = startedAt - Overlap;
            foreach (var id in _state.Seen.Where(entry => entry.Value < oldest).Select(entry => entry.Key).ToList())
                _state.Seen.Remove(id);
            Save();
            return !pass.Retried;
        }
        catch (Exception e) when (!MustStop(e, cancellationToken))
        {
            // A failed list, an unreadable answer, a state file that cannot be written: this pass is over.
            _log($"Stopped this pass: {Describe(e)}. Trying again at the next one.");
            return false;
        }
    }

    private async Task<bool> VisitListedAsync(Pass pass, CancellationToken cancellationToken)
    {
        await foreach (var shipment in ListAsync(new List<string> { "ready", "changed_since_export" }, _state.WorkCursor, cancellationToken))
        {
            // One already in State.Waiting is left to the waiting phase, which reads it by id: a few bad
            // shipments at the head of the list must not hide the older ones behind them, pass after pass.
            if (_state.Waiting.Contains(shipment.Id))
                continue;
            // Skip only when this very version was done. By id alone, a shipment that
            // changed since would never be imported again.
            if (_state.Seen.TryGetValue(shipment.Id, out var seen) && seen == shipment.UpdatedAt)
                continue;
            pass.Visited.Add(shipment.Id);
            if (!await VisitAsync(shipment.Id, shipment, pass, cancellationToken))
                return false;
        }
        return true;
    }

    // The server does not always move updated_at when a shipment gets ready again (an admin confirms
    // corrected figures of a shipment that stays changed_since_export; a blocking check clears), so
    // "it comes back in the list" is not enough. Every shipment we started on and did not finish is
    // in State.Waiting, in order, and is read by id on every pass. One that fails again goes to the
    // end, so the healthy ones are reached within a pass or two.
    private async Task<bool> VisitWaitingAsync(Pass pass, CancellationToken cancellationToken)
    {
        foreach (var id in _state.Waiting.Where(id => !pass.Visited.Contains(id)).ToList())
            if (!await VisitAsync(id, null, pass, cancellationToken))
                return false;
        return true;
    }

    /// <summary>
    /// One shipment, whatever happens to it. Returns false when the pass must end: the rate limit
    /// outlived the client's retries, or the API looks down (3 in a row). A bad token, cancellation
    /// and a state file that cannot be written throw; every other failure is this shipment's and becomes Retry.
    /// </summary>
    private async Task<bool> VisitAsync(string id, Shipment? listed, Pass pass, CancellationToken cancellationToken)
    {
        var updatedAt = listed?.UpdatedAt;
        var endPass = false;
        try
        {
            var shipment = listed ?? (await _trackberry.Shipments.GetShipmentAsync(id, cancellationToken: cancellationToken)).Ok()!;
            updatedAt = shipment.UpdatedAt;
            Apply(id, updatedAt, await ProcessAsync(shipment, cancellationToken), pass);
            pass.ApiDownInARow = 0;
        }
        catch (Exception e) when (MustStop(e, cancellationToken) || e is StateFailure)
        {
            throw;
        }
        catch (NotFoundException e) when (e.Code == "resource_missing")
        {
            // Deleted or merged. Never delete the ERP's record for it: a person decides.
            try
            {
                _log($"{id}: gone from Trackberry ({Describe(e)}).{AboutRecord(id)}");
                Apply(id, updatedAt, Outcome.Done, pass);
            }
            catch (ErpFailure f)
            {
                endPass = Failed(id, updatedAt, f, pass);
            }
        }
        catch (RateLimitException e)
        {
            _log($"{id}: {Describe(e)}. Ending this pass.");
            return false;
        }
        catch (Exception e)
        {
            // Trackberry's answer or the ERP failed for this shipment only: log it, look again next pass, go on.
            // A 4xx that is not the token (400 invalid_packing_line, already_exported, a proxy's 404) lands here too.
            endPass = Failed(id, updatedAt, e, pass);
        }
        Save();  // After each shipment, and before the pass is cut short: a crash loses little.
        return !endPass;
    }

    // This shipment failed: log whose fault it was, queue it for the next pass, say whether the pass should end.
    private bool Failed(string id, DateTimeOffset? updatedAt, Exception e, Pass pass)
    {
        var who = e switch
        {
            ErpFailure => "the ERP failed",
            TrackberryException or HttpRequestException or TimeoutException or System.Text.Json.JsonException => "Trackberry",
            _ => "unexpected error",
        };
        _log($"{id}: {who}: {Describe(e)}");
        Apply(id, updatedAt, Outcome.Retry, pass);
        pass.ApiDownInARow = IsApiDown(e) ? pass.ApiDownInARow + 1 : 0;
        if (pass.ApiDownInARow < 3)
            return false;
        _log("The API looks down (3 shipments in a row). Ending this pass.");
        return true;
    }

    private void Apply(string id, DateTimeOffset? updatedAt, Outcome outcome, Pass pass)
    {
        if (outcome == Outcome.Done)
        {
            _state.Waiting.RemoveAll(waiting => waiting == id);
            if (updatedAt is { } at)
                _state.Seen[id] = at;
            return;
        }
        // Waiting and Retry are both looked at again by id on every pass, so neither needs the list to bring it back.
        // Retry goes to the end of the line.
        if (outcome == Outcome.Retry)
            _state.Waiting.Remove(id);
        if (!_state.Waiting.Contains(id))
            _state.Waiting.Add(id);
        pass.Retried |= outcome == Outcome.Retry;
    }

    // The worker's own file: a disk error here is not Trackberry's or the ERP's failure.
    private void Save()
    {
        try { _store.Save(_state); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new StateFailure(e); }
    }

    /// <summary>One pass of the dates poll. Returns false when it was cut short or the ERP failed on a shipment.</summary>
    public async Task<bool> DatesPollAsync(CancellationToken cancellationToken = default)
    {
        var startedAt = _clock();
        var failed = false;
        try
        {
            _state.DatesCursor ??= startedAt;  // Nothing was imported by this worker before now.
            await foreach (var shipment in ListAsync(new List<string> { "exported" }, _state.DatesCursor, cancellationToken))
            {
                try
                {
                    // A shipment someone else exported has no record here: not ours to touch.
                    // This poll never calls erp_export: the dates are not part of the figures.
                    if (_erp.Find(shipment.Id) is { } record && _erp.UpdateDates(record, shipment))
                        _log($"{shipment.Id}: dates updated");
                }
                catch (ErpFailure e)
                {
                    _log($"{shipment.Id}: the ERP failed: {Describe(e)}");
                    failed = true;
                }
            }
            if (!failed)
            {
                _state.DatesCursor = startedAt;
                Save();
            }
            return !failed;
        }
        catch (Exception e) when (!MustStop(e, cancellationToken))
        {
            _log($"Stopped this pass: {Describe(e)}. Trying again at the next one.");
            return false;
        }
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

    private async Task<Outcome> ProcessAsync(Shipment shipment, CancellationToken cancellationToken)
    {
        if (shipment.Archived)
        {
            // Lists leave archived shipments out, but a read by id (from State.Waiting) returns them.
            // Do not import, update or export one: a person decides what the ERP does with it.
            _log($"{shipment.Id}: archived in Trackberry. Not imported.{AboutRecord(shipment.Id)}");
            return Outcome.Done;
        }

        var record = _erp.Find(shipment.Id);
        if (record is { Recorded: false })
        {
            // The last run stopped between writing the record and telling Trackberry (or between
            // Trackberry's answer and MarkRecorded). Send the version the record was written from.
            switch (await ExportAsync(record, cancellationToken))
            {
                case ExportResult.Exported: return Outcome.Done;
                case ExportResult.NotReady: return Outcome.Waiting;
                // Changed or unknown version: carry on, read again and update.
            }
        }

        var consignment = (await _trackberry.Shipments.GetErpConsignmentAsync(shipment.Id, grouping: "pallet_lines", cancellationToken: cancellationToken)).Ok()!;
        if (consignment.ReviewStatus is not ("ready" or "changed_since_export"))
        {
            // It moved on since the list: a status change moves updated_at, so it comes back if it matters.
            if (consignment.ReviewStatus == "exported" && record is null)
                _log($"{shipment.Id}: Trackberry says it was exported, but the ERP has no record of it. Check by hand.");
            return Outcome.Done;
        }

        if (record is null && consignment.ReviewStatus == "changed_since_export")
        {
            // Trackberry says the ERP has it, the ERP says it does not. Creating it could make a duplicate.
            _log($"{shipment.Id}: Trackberry says it was exported, but the ERP has no record of it. Not creating it: a person decides.");
            return Outcome.Done;
        }

        // The supplier comes from the consignment, never from the listed shipment: the figures version
        // covers the consignment's supplier code, and the listed shipment can be minutes old.
        var errors = _erp.Validate(shipment, consignment);
        if (errors.Count > 0)
        {
            // All of them in one call: a new report replaces the last one. Nothing is created: a
            // shipment is imported whole or not at all.
            var report = new ReportErpImportFailedRequest(errors.Take(500).Select(ToApiError).ToList());
            await _trackberry.ShipmentActions.ReportErpImportFailedAsync(shipment.Id, report, cancellationToken: cancellationToken);
            _log($"{shipment.Id}: {Math.Min(errors.Count, 500)} error(s) reported" + (errors.Count > 500 ? $", {errors.Count - 500} left out (the limit is 500)" : ""));
            return Outcome.Done;
        }

        // From here the ERP changes. Remember the shipment first: whatever stops us before Done (a crash,
        // an ERP error, Trackberry refusing) finds it again by id.
        if (!_state.Waiting.Contains(shipment.Id))
            _state.Waiting.Add(shipment.Id);
        Save();
        record = record is null ? _erp.Create(shipment, consignment) : _erp.Update(record, shipment, consignment);
        switch (await ExportAsync(record, cancellationToken))
        {
            case ExportResult.Exported: return Outcome.Done;
            case ExportResult.UnknownVersion: return Outcome.Retry;
            // Corrected while importing, or not ready yet: the record stays and a later pass takes it up again.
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

    private static ReportErpImportFailedRequestErrorsInner ToApiError(ErpError error)
    {
        var message = error.Message.Length <= 500 ? error.Message : error.Message[..500];
        // An error about the whole shipment names no line and no codes.
        if (error.PackingLineId is null)
            return new(error.Code, message);
        // The article codes are only read for unknown_article and unknown_sub_article. Cast so that a
        // null code is sent as an explicit null, not left out.
        var codes = error.Code is ReportErpImportFailedRequestErrorsInner.CodeEnum.UnknownArticle or ReportErpImportFailedRequestErrorsInner.CodeEnum.UnknownSubArticle;
        return codes
            ? new(error.Code, message, error.PackingLineId, default, (string?)error.ArticleCode, (string?)error.SubArticleCode)
            : new(error.Code, message, error.PackingLineId);
    }

    // A failing ERP lookup here is the ERP failing for this shipment: the caller retries it.
    private string AboutRecord(string id) =>
        _erp.Find(id) is { } record ? $" The ERP still has {record.ErpReference}: someone should look at it." : "";

    // A bad token cannot be fixed by retrying, and cancellation is the caller stopping us.
    private static bool MustStop(Exception e, CancellationToken cancellationToken) =>
        e is AuthenticationException or PermissionException || (e is OperationCanceledException && cancellationToken.IsCancellationRequested);

    // The client retried 429, 502, 503, 504, timeouts and connection failures already. It does NOT
    // retry a 500. Several of these in a row mean the API is down, not the shipment.
    private static bool IsApiDown(Exception e) =>
        e is HttpRequestException or TimeoutException || e is TrackberryException { StatusCode: >= System.Net.HttpStatusCode.InternalServerError };

    private static string Describe(Exception e) => e switch
    {
        TrackberryException t => $"{(int)t.StatusCode} {t.Code} {t.Message} (param {t.Param ?? "-"}, request {t.RequestId ?? "-"})",
        ErpFailure f => $"{f.InnerException!.GetType().Name}: {f.InnerException.Message}",
        StateFailure s => $"the state file could not be written: {s.InnerException!.Message}",
        HttpRequestException or TimeoutException => $"network: {e.Message}",
        _ => $"{e.GetType().Name}: {e.Message}",
    };
}
