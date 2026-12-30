using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Trackberry.Client;
using Trackberry.Model;
using Trackberry.Tests.Support;
using Xunit;

namespace Trackberry.Tests;

public class ErpEntriesTests
{
    private const string Entries = "/shipments/{shipment_id}/erp_entries";

    [Fact]
    public async Task An_entry_is_recorded_with_everything_that_was_compared()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.Created, Spec.Example(Entries, "post", "201"));
        using var client = Clients.Make(fake);
        var key = Guid.NewGuid();
        var enteredAt = new DateTimeOffset(2026, 12, 3, 10, 30, 0, TimeSpan.FromHours(1));

        var entry = (await client.ShipmentActions.RecordErpEntryAsync("shp_812", new RecordErpEntryRequest(key, "figures", enteredAt, "OFFICE-PC-2", new List<RecordErpEntryRequestChecksInner>
        {
            new("Supplier", RecordErpEntryRequestChecksInner.ResultEnum.Verified, field: "supplier.erp_code", expected: "10442", shown: "10442"),
            new("Boxes", RecordErpEntryRequestChecksInner.ResultEnum.Unverified, lineId: "pln_9001", lineNumber: 1, expected: "80", reason: "The column was not visible."),
        }, erpReference: "ERP-2026-0042", reservationId: "erv_31"))).Created()!;

        Assert.Equal("ere_57", entry.Id);
        Assert.Equal((1, 0, 1), (entry.Counts.Verified, entry.Counts.Different, entry.Counts.Unverified));
        var request = fake.Requests.Single();
        Assert.EndsWith("/shipments/shp_812/erp_entries", request.Uri.ToString());
        var body = JsonNode.Parse(request.Body!)!;
        Assert.Equal(key.ToString(), (string?)body["key"]);
        // The API refuses a time without an offset.
        Assert.Matches(@"(Z|[+-]\d\d:\d\d)$", (string?)body["entered_at"]);
        Assert.Equal(enteredAt, DateTimeOffset.Parse((string)body["entered_at"]!));
        Assert.Equal("erv_31", (string?)body["reservation_id"]);
        Assert.Equal("verified", (string?)body["checks"]![0]!["result"]);
        Assert.Equal("supplier.erp_code", (string?)body["checks"]![0]!["field"]);
        Assert.Equal(1, (int)body["checks"]![1]!["line_number"]!);
        Assert.Equal("The column was not visible.", (string?)body["checks"]![1]!["reason"]);
    }

    // What a program does after a restart, when it does not know whether the first call arrived.
    [Fact]
    public async Task A_key_the_shipment_has_already_answers_with_its_entry()
    {
        using var client = Clients.Make(new FakeHandler().Json(HttpStatusCode.OK, Spec.Example(Entries, "post")));

        var answer = await client.ShipmentActions.RecordErpEntryAsync("shp_812", new RecordErpEntryRequest(Guid.NewGuid(), "figures", DateTimeOffset.UtcNow, "OFFICE-PC-2", new List<RecordErpEntryRequestChecksInner>()));

        Assert.Null(answer.Created());
        Assert.Equal("ere_57", answer.Ok()!.Id);
    }

    [Fact]
    public async Task Entries_are_listed_without_their_checks_and_read_with_them()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, Spec.Example(Entries, "get")).Json(HttpStatusCode.OK, Spec.Example(Entries + "/{id}", "get"));
        using var client = Clients.Make(fake);

        var listed = new List<ErpEntrySummary>();
        await foreach (var item in client.ListAllAsync((after, ct) => client.Shipments.ListErpEntriesAsync("shp_812", startingAfter: after, cancellationToken: ct))) listed.Add(item);
        var entry = (await client.Shipments.GetErpEntryAsync("shp_812", listed.Single().Id)).Ok()!;

        Assert.Single(listed[0].Pictures);
        Assert.Equal(new[] { ErpEntryChecksInner.ResultEnum.Verified, ErpEntryChecksInner.ResultEnum.Unverified }, entry.Checks.Select(check => check.Result));
        Assert.Null(entry.Checks[1].Shown);
        Assert.EndsWith("/shipments/shp_812/erp_entries/ere_57", fake.Requests[1].Uri.ToString());
    }

    [Fact]
    public async Task A_picture_is_sent_whole_again_when_the_first_try_fails()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.ServiceUnavailable, "{}").Json(HttpStatusCode.Created, Spec.Example(Entries.Replace("erp_entries", "erp_entries/{erp_entry_id}/pictures"), "post", "201"));
        using var client = Clients.Make(fake);
        using var picture = new MemoryStream(Encoding.UTF8.GetBytes("the picture's bytes"));

        var added = (await client.ShipmentActions.AddErpEntryPictureAsync("shp_812", "ere_57", new FileParameter(picture, "header.png", "image/png"), position: 1)).Created()!;

        Assert.StartsWith("eep_", added.Id);
        Assert.Equal(2, fake.Requests.Count);
        Assert.Equal(fake.Requests[0].Header("Idempotency-Key"), fake.Requests[1].Header("Idempotency-Key"));
        Assert.All(fake.Requests, request =>
        {
            Assert.EndsWith("/shipments/shp_812/erp_entries/ere_57/pictures", request.Uri.ToString());
            foreach (var part in new[] { "the picture's bytes", "image/png", "position" }) Assert.Contains(part, request.Body);
        });
    }
}
