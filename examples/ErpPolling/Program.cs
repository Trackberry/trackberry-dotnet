// An ERP import loop: every shipment ready for the ERP (or changed since its last
// export), read as an ERP consignment, imported, then recorded as exported with the
// figures version that was imported, so a later change shows up again.
//
//   TRACKBERRY_API_TOKEN=tb_... dotnet run --project examples/ErpPolling
using Trackberry;
using Trackberry.Model;

using var trackberry = new TrackberryClient();  // Reads TRACKBERRY_API_TOKEN.

Console.WriteLine(await trackberry.IsSandboxAsync() ? "Sandbox organization" : "Live organization");

var lastPoll = DateTimeOffset.UtcNow.AddDays(-7).ToString("yyyy-MM-ddTHH:mm:ssZ");

await foreach (var shipment in trackberry.ListAllAsync((after, ct) => trackberry.Shipments.ListShipmentsAsync(
    erpStatus: new List<string> { "ready", "changed_since_export" },
    updatedAfter: lastPoll,
    limit: 100,
    startingAfter: after, cancellationToken: ct)))
{
    var consignment = (await trackberry.Shipments.GetErpConsignmentAsync(shipment.Id)).Ok()!;
    Console.WriteLine($"{shipment.Id} {shipment.Reference}: {consignment.Lines.Count} row(s), figures {consignment.FiguresVersion}");

    foreach (var row in consignment.Lines)
    {
        // Each row is a line or a group, depending on the consignment's grouping.
        if (row.ErpConsignmentLine is { } line)
            Console.WriteLine($"  line {line.PackingLineId}: {line.PalletBoxCount} box(es)");
        else if (row.ErpConsignmentGroup is { } group)
            Console.WriteLine($"  group of {group.PackingLineIds.Count} line(s)");
    }

    // ... import the consignment into the ERP here ...

    try
    {
        var export = (await trackberry.ShipmentActions.RecordErpExportAsync(
            shipment.Id, new RecordErpExportRequest(consignment.FiguresVersion))).Ok()!;
        Console.WriteLine($"  recorded: {export.ReviewStatus}");
    }
    catch (InvalidRequestException e) when (e.Code == "unknown_figures_version")
    {
        // The figures changed while importing: the shipment comes back on the next poll.
        Console.WriteLine($"  changed meanwhile ({e.RequestId}), will import again");
    }
}
