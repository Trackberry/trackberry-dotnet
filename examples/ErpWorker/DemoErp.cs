using System.Text.Json;
using System.Text.Json.Serialization;
using Trackberry.Model;

namespace ErpWorkerExample;

/// <summary>
/// An ERP that keeps its records in a JSON file, so the example runs with nothing installed.
/// Every write replaces the file whole (temp file, then rename), which stands in for a transaction.
/// </summary>
public sealed class DemoErp : IErp
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, RespectNullableAnnotations = true };

    private readonly string _path;

    public DemoErp(string path) => _path = path;

    private sealed class Book
    {
        [JsonRequired]
        public int Last { get; set; }
        [JsonRequired]
        public Dictionary<string, ErpRecord> Records { get; set; } = new();
    }

    public ErpRecord? Find(string shipmentId) => Load().Records.GetValueOrDefault(shipmentId);

    public List<ErpError> Validate(Shipment shipment, ErpConsignment consignment)
    {
        var errors = new List<ErpError>();

        // The supplier is read from the consignment: the figures version covers its code, and the listed shipment can be minutes old.
        // An error about the whole shipment has no packing line.
        if (string.IsNullOrWhiteSpace(consignment.Supplier?.ErpCode))
            errors.Add(new ErpError(ReportErpImportFailedRequestErrorsInner.CodeEnum.UnknownSupplier,
                $"The supplier {consignment.Supplier?.Name ?? "(none)"} has no code in the ERP"));

        foreach (var line in Lines(consignment).Where(line => string.IsNullOrWhiteSpace(line.ArticleCode)))
            // Send both codes exactly as read (null stays null): with them, Trackberry clears the error
            // once its catalogue gives the line other codes.
            errors.Add(new ErpError(ReportErpImportFailedRequestErrorsInner.CodeEnum.UnknownArticle,
                $"No article in the ERP for {line.ProduceName} {line.Variety} {line.Calibre} {line.PackFormat}",
                line.PackingLineId, line.ArticleCode, line.SubArticleCode));

        foreach (var line in Lines(consignment).Where(line => line.BoxCount is null))
            errors.Add(new ErpError(ReportErpImportFailedRequestErrorsInner.CodeEnum.InvalidValue, "The line has no box count", line.PackingLineId));

        return errors;
    }

    public ErpRecord Create(Shipment shipment, ErpConsignment consignment)
    {
        var book = Load();
        var record = new ErpRecord
        {
            ShipmentId = shipment.Id,
            ErpReference = $"DEMO-{++book.Last:D4}",
            SupplierErpCode = consignment.Supplier?.ErpCode,
            FiguresVersion = consignment.FiguresVersion,
            Recorded = false,
            Lines = Lines(consignment).Select(ToErpLine).ToList(),
            Dates = ErpDates.From(shipment),
        };
        book.Records[shipment.Id] = record;
        Save(book);
        return record;
    }

    public ErpRecord Update(ErpRecord record, Shipment shipment, ErpConsignment consignment)
    {
        // A real ERP: once goods are received, show a person the changed quantities instead of overwriting them.
        var incoming = Lines(consignment).ToDictionary(line => line.PackingLineId);
        record.Lines.RemoveAll(line => !incoming.ContainsKey(line.PackingLineId));
        foreach (var line in record.Lines)
        {
            var fresh = ToErpLine(incoming[line.PackingLineId]);
            line.ArticleCode = fresh.ArticleCode;
            line.SubArticleCode = fresh.SubArticleCode;
            line.BoxCount = fresh.BoxCount;
        }
        var held = record.Lines.Select(line => line.PackingLineId).ToHashSet();
        record.Lines.AddRange(incoming.Values.Where(line => !held.Contains(line.PackingLineId)).Select(ToErpLine));

        record.SupplierErpCode = consignment.Supplier?.ErpCode;
        record.FiguresVersion = consignment.FiguresVersion;
        record.Recorded = false;
        record.Dates = ErpDates.From(shipment);
        Store(record);
        return record;
    }

    public bool UpdateDates(ErpRecord record, Shipment shipment)
    {
        var dates = ErpDates.From(shipment);
        if (record.Dates.SameAs(dates))
            return false;
        record.Dates = dates;
        Store(record);
        return true;
    }

    public void MarkRecorded(ErpRecord record)
    {
        record.Recorded = true;
        Store(record);
    }

    // The pallet_lines view has one row per packing line. (The grouped view would give groups.)
    private static IEnumerable<ErpConsignmentLine> Lines(ErpConsignment consignment) =>
        consignment.Lines.Select(row => row.ErpConsignmentLine).OfType<ErpConsignmentLine>();

    private static ErpLine ToErpLine(ErpConsignmentLine line) => new()
    {
        PackingLineId = line.PackingLineId,
        ArticleCode = line.ArticleCode,
        SubArticleCode = line.SubArticleCode,
        BoxCount = line.BoxCount!.Value,  // Validate refused lines without one.
    };

    private void Store(ErpRecord record)
    {
        var book = Load();
        book.Records[record.ShipmentId] = record;
        Save(book);
    }

    private Book Load()
    {
        if (!File.Exists(_path))
            return new Book();
        try { return JsonSerializer.Deserialize<Book>(File.ReadAllText(_path), Json) ?? throw new JsonException("it holds null"); }
        catch (JsonException e) { throw new InvalidDataException($"The demo ERP file {_path} is not readable: {e.Message}", e); }
    }

    private void Save(Book book) => AtomicFile.Write(_path, JsonSerializer.Serialize(book, Json));
}
