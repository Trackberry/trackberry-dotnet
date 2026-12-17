using Trackberry.Model;

namespace ErpWorkerExample;

/// <summary>One pallet line as the ERP holds it. <see cref="PackingLineId"/> is how a line is matched on update.</summary>
public sealed class ErpLine
{
    public string PackingLineId { get; set; } = "";
    public string? ArticleCode { get; set; }
    public string? SubArticleCode { get; set; }
    public int BoxCount { get; set; }
}

/// <summary>The calendar dates the ERP wants, at the port where each happens (see <see cref="ErpDates.From"/>).</summary>
public sealed class ErpDates
{
    public DateOnly? Eta { get; set; }
    public DateOnly? Etd { get; set; }
    public string? OriginPort { get; set; }
    public string? DestinationPort { get; set; }

    public bool SameAs(ErpDates other) =>
        Eta == other.Eta && Etd == other.Etd && OriginPort == other.OriginPort && DestinationPort == other.DestinationPort;

    public static ErpDates From(Shipment shipment) => new()
    {
        Eta = LocalDate(shipment.EffectiveEta, shipment.Destination.Timezone),
        Etd = LocalDate(shipment.Etd, shipment.Origin.Timezone),
        OriginPort = shipment.Origin.Code,
        DestinationPort = shipment.Destination.Code,
    };

    // Trackberry sends UTC instants and the port's UTC offset ("+01:00"). The ERP wants the day
    // on the wall at the port, which can differ from the UTC day: 23:30Z is already tomorrow in
    // Rotterdam. A missing or unreadable offset means UTC.
    public static DateOnly? LocalDate(DateTimeOffset? instant, string? offset)
    {
        if (instant is not { } value)
            return null;
        var zone = TimeSpan.Zero;
        // DateTimeOffset takes whole minutes within 14 hours either way; anything else is read as UTC.
        if (offset != null && TimeSpan.TryParse(offset.TrimStart('+'), out var parsed)
            && Math.Abs(parsed.TotalHours) <= 14 && parsed.Ticks % TimeSpan.TicksPerMinute == 0)
            zone = parsed;
        try { return DateOnly.FromDateTime(value.ToOffset(zone).DateTime); }
        catch (ArgumentOutOfRangeException) { return DateOnly.FromDateTime(value.UtcDateTime); }
    }
}

/// <summary>A shipment as the ERP holds it. <see cref="FiguresVersion"/> is the version of the figures it was written from.</summary>
public sealed class ErpRecord
{
    public string ShipmentId { get; set; } = "";
    public string ErpReference { get; set; } = "";
    /// <summary>The supplier's ERP code as the consignment gave it with these figures.</summary>
    public string? SupplierErpCode { get; set; }
    public string? FiguresVersion { get; set; }
    /// <summary>False from the moment the record is written until Trackberry has been told, so a crash in between is found on the next run.</summary>
    public bool Recorded { get; set; }
    public List<ErpLine> Lines { get; set; } = new();
    public ErpDates Dates { get; set; } = new();
}

/// <summary>An error to report to Trackberry. Codes are those of <c>report_erp_import_failed</c>.</summary>
public sealed record ErpError(
    ReportErpImportFailedRequestErrorsInner.CodeEnum Code,
    string Message,
    string? PackingLineId = null,
    string? ArticleCode = null,
    string? SubArticleCode = null);

/// <summary>
/// The only part you replace: your ERP. Each method is one call into your database or API.
/// Methods that write must do it in ONE transaction, so a crash leaves either nothing or a whole record.
/// </summary>
public interface IErp
{
    /// <summary>The record of this shipment, or null when the ERP has none.</summary>
    ErpRecord? Find(string shipmentId);

    /// <summary>Everything that would stop the import, all of it: Trackberry shows each error on its line.</summary>
    List<ErpError> Validate(Shipment shipment, ErpConsignment consignment);

    /// <summary>Writes the shipment, the figures version and its lines, with Recorded = false.</summary>
    ErpRecord Create(Shipment shipment, ErpConsignment consignment);

    /// <summary>
    /// The shipment changed after it was imported: match lines by packing_line_id, update those in both,
    /// remove those gone, add new ones. Stores the new figures version and sets Recorded = false.
    /// After goods receipt, show the changed quantities to a person instead of overwriting them.
    /// </summary>
    ErpRecord Update(ErpRecord record, Shipment shipment, ErpConsignment consignment);

    /// <summary>Writes the dates of the shipment when they differ from the record's. Returns whether anything changed.</summary>
    bool UpdateDates(ErpRecord record, Shipment shipment);

    /// <summary>Trackberry has the export: the record no longer waits.</summary>
    void MarkRecorded(ErpRecord record);
}
