using System.Net;
using System.Text.Json.Nodes;
using System.Web;
using ErpWorkerExample;
using Trackberry.Tests.Support;
using Xunit;

namespace Trackberry.Tests;

/// <summary>The reference ERP worker (examples/ErpWorker), against the fake transport, a demo ERP and a state file in a temp directory.</summary>
public class ErpWorkerTests
{
    private const string Consignment = "/shipments/{shipment_id}/erp_consignment";
    private const string Export = "/shipments/{shipment_id}/erp_export";
    private const string Failed = "/shipments/{shipment_id}/erp_import_failed";

    private sealed class Rig : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("erp-worker-").FullName;
        private readonly TrackberryClient _client;

        public FakeHandler Fake { get; } = new();
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-12-10T10:00:00Z");
        public List<string> Log { get; } = new();
        public DemoErp Erp { get; }
        public ErpWorker Worker { get; private set; } = null!;
        private readonly StateStore _store;

        public Rig()
        {
            // No retries: an answer the client would retry reaches the worker as the error it is after the retries.
            _client = Clients.Make(Fake, configure: options => options.MaxRetries = 0);
            Erp = new DemoErp(Path.Combine(_dir, "erp.json"));
            _store = new StateStore(Path.Combine(_dir, "state.json"));
            Restart();
        }

        /// <summary>A new process: the worker reads its state file again.</summary>
        public void Restart() => Worker = new ErpWorker(_client, Erp, _store, () => Now, Log.Add);

        public Task<bool> Work() => Worker.WorkPollAsync();
        public Task<bool> Dates() => Worker.DatesPollAsync();

        public Rig Page(bool hasMore, params JsonNode[] shipments) => Add(Spec.Page("/shipments", shipments, hasMore));
        public Rig Answer(string json) => Add(json);
        private Rig Add(string json) { Fake.Json(HttpStatusCode.OK, json); return this; }

        public Rig Consigned(string id, string version, string status, params (string Line, string? Article, int Boxes)[] lines)
        {
            var consignment = Spec.ExampleNode(Consignment, "get");
            var template = consignment["lines"]![0]!.DeepClone();
            consignment["shipment_id"] = id;
            consignment["figures_version"] = version;
            consignment["review_status"] = status;
            consignment["lines"] = new JsonArray(lines.Select(line =>
            {
                var row = template.DeepClone();
                row["packing_line_id"] = line.Line;
                row["article_code"] = line.Article;
                row["sub_article_code"] = null;
                row["box_count"] = line.Boxes;
                return (JsonNode?)row;
            }).ToArray());
            return Add(consignment.ToJsonString());
        }

        public Rig Exported(string id, string status = "exported")
        {
            var export = Spec.ExampleNode(Export, "post");
            export["shipment_id"] = id;
            export["review_status"] = status;
            return Add(export.ToJsonString());
        }

        public Rig Refused(HttpStatusCode status, string code, string type = "invalid_request_error")
        {
            Fake.Error(status, type, code);
            return this;
        }

        public Rig Reported()
        {
            Fake.Json(HttpStatusCode.Created, Spec.ExampleNode(Failed, "post", "201").ToJsonString());
            return this;
        }

        /// <summary>Every request as "METHOD /path", the API's prefix left out.</summary>
        public List<string> Calls => Fake.Requests.Select(r => $"{r.Method} {r.Uri.AbsolutePath.Replace("/api/v1", "")}").ToList();

        public SeenRequest Request(int index) => Fake.Requests[index];

        public void Dispose() => Directory.Delete(_dir, recursive: true);
    }

    private static JsonNode Shipment(string id, string updatedAt, string erpStatus = "ready")
    {
        var shipment = Spec.Item("/shipments", "id", id);
        shipment["updated_at"] = updatedAt;
        shipment["erp_status"] = erpStatus;
        return shipment;
    }

    private static (string Line, string? Article, int Boxes) Line(string id, int boxes = 10, string? article = "12030") => (id, article, boxes);

    private static string? Query(SeenRequest request, string name) => HttpUtility.ParseQueryString(request.Uri.Query)[name];

    private static JsonNode Body(SeenRequest request) => JsonNode.Parse(request.Body!)!;

    private static readonly string[] Ready = { "GET /shipments/shp_1/erp_consignment", "POST /shipments/shp_1/erp_export" };

    [Fact]
    public async Task A_ready_shipment_is_created_and_exported_with_the_version_read_and_the_erp_reference()
    {
        using var rig = new Rig();
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z"))
            .Consigned("shp_1", "v1", "ready", Line("pln_1", 12), Line("pln_2", 8))
            .Exported("shp_1");

        Assert.True(await rig.Work());

        Assert.Equal(new[] { "GET /shipments" }.Concat(Ready), rig.Calls);
        Assert.Equal("pallet_lines", Query(rig.Request(1), "grouping"));
        Assert.Equal("v1", (string?)Body(rig.Request(2))["figures_version"]);
        Assert.Equal("DEMO-0001", (string?)Body(rig.Request(2))["erp_reference"]);
        var record = rig.Erp.Find("shp_1")!;
        Assert.True(record.Recorded);
        Assert.Equal(new[] { 12, 8 }, record.Lines.Select(line => line.BoxCount));
        Assert.Equal(DateTimeOffset.Parse("2026-12-10T10:00:00Z"), rig.Worker.State.WorkCursor);
    }

    [Fact]
    public async Task A_record_left_unrecorded_by_a_crash_is_only_exported_with_its_stored_version()
    {
        using var rig = new Rig();
        // The first run writes the record, then the export fails: the process "crashes" between the two.
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z")).Consigned("shp_1", "v1", "ready", Line("pln_1"));
        rig.Fake.Throw(new HttpRequestException("connection reset"));
        Assert.False(await rig.Work());
        Assert.False(rig.Erp.Find("shp_1")!.Recorded);
        Assert.Null(rig.Worker.State.WorkCursor);

        rig.Restart();
        var before = rig.Fake.Requests.Count;
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z")).Exported("shp_1");
        Assert.True(await rig.Work());

        Assert.Equal(new[] { "GET /shipments", "POST /shipments/shp_1/erp_export" }, rig.Calls.Skip(before));
        Assert.Equal("v1", (string?)Body(rig.Request(before + 1))["figures_version"]);
        Assert.Equal("DEMO-0001", rig.Erp.Find("shp_1")!.ErpReference);
        Assert.True(rig.Erp.Find("shp_1")!.Recorded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_pending_export_that_is_stale_reads_again_updates_and_exports_the_new_version(bool answeredChanged)
    {
        using var rig = new Rig();
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z")).Consigned("shp_1", "v1", "ready", Line("pln_1"));
        rig.Fake.Throw(new HttpRequestException("connection reset"));
        await rig.Work();
        var before = rig.Fake.Requests.Count;

        rig.Restart();
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:59:00Z", "changed_since_export"));
        if (answeredChanged)
            rig.Exported("shp_1", "changed_since_export");  // Recorded, but the figures moved meanwhile.
        else
            rig.Refused(HttpStatusCode.BadRequest, "unknown_figures_version");
        rig.Consigned("shp_1", "v2", "changed_since_export", Line("pln_1", 7)).Exported("shp_1");
        Assert.True(await rig.Work());

        Assert.Equal(new[] { "GET /shipments", "POST /shipments/shp_1/erp_export", "GET /shipments/shp_1/erp_consignment", "POST /shipments/shp_1/erp_export" }, rig.Calls.Skip(before));
        Assert.Equal("v1", (string?)Body(rig.Request(before + 1))["figures_version"]);
        Assert.Equal("v2", (string?)Body(rig.Request(before + 3))["figures_version"]);
        var record = rig.Erp.Find("shp_1")!;
        Assert.Equal(7, Assert.Single(record.Lines).BoxCount);
        Assert.True(record.Recorded);
    }

    [Fact]
    public async Task A_changed_shipment_updates_lines_by_packing_line_id_and_exports_the_new_version()
    {
        using var rig = new Rig();
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z")).Consigned("shp_1", "v1", "ready", Line("pln_a", 10), Line("pln_b", 5)).Exported("shp_1");
        await rig.Work();

        rig.Now = rig.Now.AddMinutes(10);
        var before = rig.Fake.Requests.Count;
        // pln_a changed, pln_b is gone, pln_c is new.
        rig.Page(false, Shipment("shp_1", "2026-12-10T10:05:00Z", "changed_since_export"))
            .Consigned("shp_1", "v2", "changed_since_export", Line("pln_a", 8), Line("pln_c", 3))
            .Exported("shp_1");
        Assert.True(await rig.Work());

        var record = rig.Erp.Find("shp_1")!;
        Assert.Equal(new[] { ("pln_a", 8), ("pln_c", 3) }, record.Lines.Select(line => (line.PackingLineId, line.BoxCount)));
        Assert.Equal("v2", (string?)Body(rig.Request(before + 2))["figures_version"]);
        Assert.Equal("DEMO-0001", record.ErpReference);
        Assert.True(record.Recorded);
    }

    [Fact]
    public async Task Changed_since_export_with_no_record_creates_and_exports_nothing()
    {
        using var rig = new Rig();
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z", "changed_since_export"))
            .Consigned("shp_1", "v2", "changed_since_export", Line("pln_1"));

        Assert.True(await rig.Work());

        Assert.Equal(new[] { "GET /shipments", "GET /shipments/shp_1/erp_consignment" }, rig.Calls);
        Assert.Null(rig.Erp.Find("shp_1"));
        Assert.Contains(rig.Log, line => line.Contains("a person decides"));
    }

    [Fact]
    public async Task Validation_errors_go_in_one_report_with_explicit_null_codes_and_nothing_is_created()
    {
        using var rig = new Rig();
        var consignment = Spec.ExampleNode(Consignment, "get");
        consignment["supplier"]!["erp_code"] = null;
        var lines = consignment["lines"]!.AsArray();
        lines[0]!["article_code"] = null;
        lines[0]!["sub_article_code"] = null;
        lines[1]!["article_code"] = null;
        lines[1]!["sub_article_code"] = "18";
        consignment["shipment_id"] = "shp_1";
        consignment["review_status"] = "ready";
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z")).Answer(consignment.ToJsonString()).Reported();

        Assert.True(await rig.Work());

        Assert.Equal(new[] { "GET /shipments", "GET /shipments/shp_1/erp_consignment", "POST /shipments/shp_1/erp_import_failed" }, rig.Calls);
        var errors = Body(rig.Request(2))["errors"]!.AsArray();
        Assert.Equal(3, errors.Count);
        Assert.Equal("unknown_supplier", (string?)errors[0]!["code"]);
        Assert.Null(errors[0]!["packing_line_id"]);
        Assert.Equal("unknown_article", (string?)errors[1]!["code"]);
        Assert.Equal("pln_70001", (string?)errors[1]!["packing_line_id"]);
        // Both codes are in the body, as explicit nulls: not left out.
        var first = errors[1]!.AsObject();
        Assert.True(first.ContainsKey("article_code") && first["article_code"] is null);
        Assert.True(first.ContainsKey("sub_article_code") && first["sub_article_code"] is null);
        Assert.Equal("18", (string?)errors[2]!["sub_article_code"]);
        Assert.True(errors[2]!.AsObject().ContainsKey("article_code") && errors[2]!["article_code"] is null);
        Assert.Null(rig.Erp.Find("shp_1"));
        Assert.NotNull(rig.Worker.State.WorkCursor);
    }

    [Fact]
    public async Task A_refused_failure_report_holds_the_cursor_and_the_shipment_is_listed_again()
    {
        using var rig = new Rig();
        var consignment = Spec.ExampleNode(Consignment, "get");
        consignment["shipment_id"] = "shp_1";
        consignment["review_status"] = "ready";
        consignment["lines"]![0]!["article_code"] = null;
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z")).Answer(consignment.ToJsonString())
            .Refused(HttpStatusCode.BadRequest, "invalid_packing_line");

        Assert.True(await rig.Work());

        Assert.Null(rig.Worker.State.WorkCursor);
        Assert.DoesNotContain("shp_1", rig.Worker.State.Seen.Keys);
        Assert.Contains(rig.Log, line => line.Contains("invalid_packing_line") && line.Contains("req_"));
    }

    [Fact]
    public async Task The_same_updated_at_is_skipped_a_new_one_is_processed_and_the_window_overlaps_by_five_minutes()
    {
        using var rig = new Rig();
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z")).Consigned("shp_1", "v1", "ready", Line("pln_1")).Exported("shp_1");
        await rig.Work();
        Assert.Null(Query(rig.Request(0), "updated_after"));  // First run: everything waiting is imported.
        Assert.Equal("100", Query(rig.Request(0), "limit"));
        Assert.Equal("ready,changed_since_export", Query(rig.Request(0), "erp_status"));

        rig.Now = DateTimeOffset.Parse("2026-12-10T10:02:00Z");
        var before = rig.Fake.Requests.Count;
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z"));  // Listed again by the overlap, unchanged.
        await rig.Work();
        Assert.Equal("2026-12-10T09:55:00Z", Query(rig.Request(before), "updated_after"));
        Assert.Single(rig.Calls.Skip(before));  // Skipped: no consignment read.

        before = rig.Fake.Requests.Count;
        rig.Now = DateTimeOffset.Parse("2026-12-10T10:04:00Z");
        rig.Page(false, Shipment("shp_1", "2026-12-10T10:03:00Z", "changed_since_export"))
            .Consigned("shp_1", "v2", "changed_since_export", Line("pln_1", 9)).Exported("shp_1");
        await rig.Work();
        Assert.Equal("2026-12-10T09:57:00Z", Query(rig.Request(before), "updated_after"));
        Assert.Contains("GET /shipments/shp_1/erp_consignment", rig.Calls.Skip(before));

        // Once the cursor is past the window an entry can never be listed again, so it is dropped.
        rig.Now = DateTimeOffset.Parse("2026-12-10T10:30:00Z");
        rig.Page(false);
        await rig.Work();
        Assert.Empty(rig.Worker.State.Seen);
    }

    [Fact]
    public async Task Every_page_of_the_list_is_processed()
    {
        using var rig = new Rig();
        rig.Page(true, Shipment("shp_2", "2026-12-10T09:58:00Z")).Consigned("shp_2", "v1", "ready", Line("pln_1")).Exported("shp_2")
            .Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z")).Consigned("shp_1", "v1", "ready", Line("pln_1")).Exported("shp_1");

        Assert.True(await rig.Work());

        Assert.Equal("shp_2", Query(rig.Request(3), "starting_after"));
        Assert.Equal(2, rig.Calls.Count(call => call.EndsWith("/erp_export")));
        Assert.NotNull(rig.Erp.Find("shp_1"));
        Assert.NotNull(rig.Erp.Find("shp_2"));
    }

    [Fact]
    public async Task A_5xx_mid_pass_ends_the_pass_and_the_next_one_does_not_redo_what_finished()
    {
        using var rig = new Rig();
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z"), Shipment("shp_2", "2026-12-10T09:58:00Z"))
            .Consigned("shp_1", "v1", "ready", Line("pln_1")).Exported("shp_1")
            .Refused(HttpStatusCode.InternalServerError, "internal_error", "api_error");

        Assert.False(await rig.Work());
        Assert.Null(rig.Worker.State.WorkCursor);
        Assert.Contains("shp_1", rig.Worker.State.Seen.Keys);

        rig.Now = rig.Now.AddMinutes(5);
        var before = rig.Fake.Requests.Count;
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z"), Shipment("shp_2", "2026-12-10T09:58:00Z"))
            .Consigned("shp_2", "v1", "ready", Line("pln_1")).Exported("shp_2");
        Assert.True(await rig.Work());

        Assert.Equal(new[] { "GET /shipments", "GET /shipments/shp_2/erp_consignment", "POST /shipments/shp_2/erp_export" }, rig.Calls.Skip(before));
        Assert.NotNull(rig.Worker.State.WorkCursor);
    }

    private static async Task NotReadyThenConfirmed(Rig rig)
    {
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z")).Consigned("shp_1", "v1", "ready", Line("pln_1"))
            .Refused(HttpStatusCode.BadRequest, "erp_not_ready");
        Assert.True(await rig.Work());

        // An admin confirms the shipment: it is listed again with a new updated_at.
        rig.Now = rig.Now.AddMinutes(5);
        rig.Page(false, Shipment("shp_1", "2026-12-10T10:03:00Z")).Exported("shp_1");
        Assert.True(await rig.Work());
    }

    [Fact]
    public async Task Not_ready_waits_with_the_cursor_moving_and_a_later_pass_exports_the_stored_record()
    {
        using var rig = new Rig();
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z")).Consigned("shp_1", "v1", "ready", Line("pln_1"))
            .Refused(HttpStatusCode.BadRequest, "erp_not_ready");

        Assert.True(await rig.Work());

        Assert.Equal(DateTimeOffset.Parse("2026-12-10T10:00:00Z"), rig.Worker.State.WorkCursor);
        Assert.DoesNotContain("shp_1", rig.Worker.State.Seen.Keys);
        Assert.False(rig.Erp.Find("shp_1")!.Recorded);

        rig.Now = rig.Now.AddMinutes(5);
        var before = rig.Fake.Requests.Count;
        rig.Page(false, Shipment("shp_1", "2026-12-10T10:03:00Z")).Exported("shp_1");
        Assert.True(await rig.Work());

        Assert.Equal(new[] { "GET /shipments", "POST /shipments/shp_1/erp_export" }, rig.Calls.Skip(before));
        Assert.True(rig.Erp.Find("shp_1")!.Recorded);
    }

    [Fact]
    public async Task No_idempotency_key_is_reused_across_two_exports_of_the_same_version()
    {
        using var rig = new Rig();
        await NotReadyThenConfirmed(rig);

        var exports = rig.Fake.Requests.Where(r => r.Uri.AbsolutePath.EndsWith("/erp_export")).ToList();
        Assert.Equal(2, exports.Count);
        Assert.All(exports, export => Assert.Equal("v1", (string?)Body(export)["figures_version"]));
        var keys = exports.Select(export => export.Header("Idempotency-Key")).ToList();
        // The client's own key per call (for its own retries): not one built from the shipment and the version.
        Assert.All(keys, key => Assert.False(string.IsNullOrEmpty(key)));
        Assert.Equal(2, keys.Distinct().Count());
        Assert.DoesNotContain(keys, key => key!.Contains("shp_1") || key.Contains("v1"));
    }

    [Fact]
    public async Task A_shipment_gone_from_trackberry_is_logged_and_done()
    {
        using var rig = new Rig();
        rig.Page(false, Shipment("shp_1", "2026-12-10T09:58:00Z")).Refused(HttpStatusCode.NotFound, "not_found", "not_found_error");

        Assert.True(await rig.Work());

        Assert.Contains("shp_1", rig.Worker.State.Seen.Keys);
        Assert.Contains(rig.Log, line => line.Contains("gone from Trackberry"));
    }

    [Fact]
    public async Task A_bad_token_stops_the_worker()
    {
        using var rig = new Rig();
        rig.Refused(HttpStatusCode.Unauthorized, "invalid_token", "authentication_error");

        await Assert.ThrowsAsync<AuthenticationException>(() => rig.Work());
        Assert.Null(rig.Worker.State.WorkCursor);
    }

    private static async Task ImportedWithDates(Rig rig, Action<JsonNode>? shape = null)
    {
        var shipment = Shipment("shp_1", "2026-12-10T09:58:00Z");
        shape?.Invoke(shipment);
        rig.Page(false, shipment).Consigned("shp_1", "v1", "ready", Line("pln_1")).Exported("shp_1");
        Assert.True(await rig.Work());
    }

    private static JsonNode Exported(string updatedAt, string eta, string tz = "+01:00")
    {
        var shipment = Shipment("shp_1", updatedAt, "exported");
        shipment["effective_eta"] = eta;
        shipment["destination"]!["timezone"] = tz;
        return shipment;
    }

    [Fact]
    public async Task A_changed_eta_updates_the_record_and_the_same_eta_does_nothing()
    {
        using var rig = new Rig();
        await ImportedWithDates(rig, shipment =>
        {
            shipment["effective_eta"] = "2026-12-20T08:00:00Z";
            shipment["destination"]!["timezone"] = "+01:00";
        });
        Assert.Equal(new DateOnly(2026, 12, 20), rig.Erp.Find("shp_1")!.Dates.Eta);
        Assert.Equal(DateTimeOffset.Parse("2026-12-10T10:00:00Z"), rig.Worker.State.DatesCursor);  // Set before the work poll.

        rig.Now = rig.Now.AddMinutes(30);
        var before = rig.Fake.Requests.Count;
        rig.Page(false, Exported("2026-12-10T10:20:00Z", "2026-12-22T08:00:00Z"));
        Assert.True(await rig.Dates());
        Assert.Equal("2026-12-10T09:55:00Z", Query(rig.Request(before), "updated_after"));
        Assert.Equal("exported", Query(rig.Request(before), "erp_status"));
        Assert.Equal(new DateOnly(2026, 12, 22), rig.Erp.Find("shp_1")!.Dates.Eta);

        rig.Log.Clear();
        rig.Now = rig.Now.AddMinutes(30);
        rig.Page(false, Exported("2026-12-10T10:50:00Z", "2026-12-22T08:00:00Z"));  // Updated, same ETA.
        Assert.True(await rig.Dates());
        Assert.DoesNotContain(rig.Log, line => line.Contains("dates updated"));

        // Two lists, and not one erp_export or consignment read in the dates polls.
        Assert.Equal(new[] { "GET /shipments", "GET /shipments" }, rig.Calls.Skip(before));
    }

    [Fact]
    public async Task The_dates_poll_converts_to_the_calendar_day_at_each_port()
    {
        using var rig = new Rig();
        await ImportedWithDates(rig);
        rig.Now = rig.Now.AddMinutes(30);
        var shipment = Exported("2026-12-10T10:20:00Z", "2026-12-20T23:30:00Z", "+01:00");  // Already tomorrow in Rotterdam.
        shipment["etd"] = "2026-12-01T01:30:00Z";
        shipment["origin"]!["timezone"] = "-05:00";  // Still the day before in Callao.
        rig.Page(false, shipment);

        await rig.Dates();

        var dates = rig.Erp.Find("shp_1")!.Dates;
        Assert.Equal(new DateOnly(2026, 12, 21), dates.Eta);
        Assert.Equal(new DateOnly(2026, 11, 30), dates.Etd);
    }

    [Theory]
    [InlineData("2026-12-20T23:30:00Z", "+01:00", "2026-12-21")]
    [InlineData("2026-12-20T00:30:00Z", "-05:30", "2026-12-19")]
    [InlineData("2026-12-20T23:30:00Z", null, "2026-12-20")]
    [InlineData("2026-12-20T23:30:00Z", "Europe/Madrid", "2026-12-20")]
    [InlineData("2026-12-20T23:30:00Z", "+99:00", "2026-12-20")]
    public void Dates_use_the_ports_offset_and_fall_back_to_utc(string instant, string? offset, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), ErpDates.LocalDate(DateTimeOffset.Parse(instant), offset));

    [Fact]
    public async Task The_dates_poll_leaves_a_shipment_with_no_record_alone()
    {
        using var rig = new Rig();
        rig.Page(false, Exported("2026-12-10T10:20:00Z", "2026-12-22T08:00:00Z"));

        Assert.True(await rig.Dates());

        Assert.Null(rig.Erp.Find("shp_1"));
        Assert.Equal(new[] { "GET /shipments" }, rig.Calls);
    }
}
