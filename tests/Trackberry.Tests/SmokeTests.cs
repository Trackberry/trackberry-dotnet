using Trackberry.Model;
using Xunit;

namespace Trackberry.Tests;

/// <summary>Runs only when <c>TRACKBERRY_BASE_URL</c> points at a Prism mock of openapi/openapi.json.</summary>
public sealed class PrismFactAttribute : FactAttribute
{
    public PrismFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TRACKBERRY_BASE_URL")))
            Skip = "TRACKBERRY_BASE_URL is not set: start the Prism mock (see README) to run the smoke tests.";
    }
}

/// <summary>
/// The SDK against a Prism mock of the spec, which answers with the spec's own examples and
/// refuses a request the spec does not allow: it checks that the client sends what the spec
/// asks (headers included) and reads back what it promises. CI starts the mock (ci.yml).
/// </summary>
[Trait("Category", "Smoke")]
public class SmokeTests : IDisposable
{
    private readonly TrackberryClient _client = new(new TrackberryOptions
    {
        ApiToken = "tb_0000000000000000000000000000000000000000",
        BaseUrl = new Uri(Environment.GetEnvironmentVariable("TRACKBERRY_BASE_URL") ?? "http://127.0.0.1:4010"),
        HttpMessageHandler = new PreferHandler { InnerHandler = new SocketsHttpHandler() },
        MaxRetries = 0,
    });

    public void Dispose() => _client.Dispose();

    [PrismFact]
    public async Task Lists_shipments_by_erp_status_and_updated_after()
    {
        var shipments = new List<Shipment>();
        await foreach (var shipment in _client.ListAllAsync((after, ct) => _client.Shipments.ListShipmentsAsync(
            erpStatus: new List<string> { "ready", "changed_since_export" }, updatedAfter: "2026-12-01T00:00:00Z", limit: 50, startingAfter: after, cancellationToken: ct)))
        {
            shipments.Add(shipment);
            break;  // The mock answers the same example page, with has_more, forever.
        }

        Assert.NotEmpty(shipments);
        Assert.StartsWith("shp_", shipments[0].Id);

        // The mock checks the cursor's shape too.
        var next = (await _client.Shipments.ListShipmentsAsync(limit: 50, startingAfter: shipments[0].Id)).Ok();
        Assert.NotNull(next);
    }

    [PrismFact]
    public async Task Reads_an_erp_consignment()
    {
        var consignment = (await _client.Shipments.GetErpConsignmentAsync("shp_812")).Ok();

        Assert.NotNull(consignment);
        Assert.False(string.IsNullOrEmpty(consignment!.FiguresVersion));
        Assert.NotEmpty(consignment.Lines);
        Assert.NotNull(consignment.Lines[0].ErpConsignmentLine);
    }

    [PrismFact]
    public async Task Records_an_erp_export_with_a_figures_version()
    {
        var response = await _client.ShipmentActions.RecordErpExportAsync("shp_812", new RecordErpExportRequest("fv_example"));

        Assert.False(string.IsNullOrEmpty(response.Ok()!.ReviewStatus));
    }

    [PrismFact]
    public async Task Downloads_a_file()
    {
        var response = await _client.Documents.DownloadDocumentFileAsync("doc_1");
        using var stream = response.Ok()!;
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);

        Assert.True(memory.Length > 0);
    }

    [PrismFact]
    public async Task Saves_and_reads_an_erp_setup()
    {
        var content = new Dictionary<string, object> { ["steps"] = Array.Empty<object>() };
        var saved = (await _client.ErpSetups.CreateErpSetupAsync(new CreateErpSetupRequest("Orders", "erp", content))).Created();
        var read = (await _client.ErpSetups.GetErpSetupAsync(saved!.Id)).Ok();

        Assert.StartsWith("ers_", read!.Id);
        Assert.NotEmpty(read.Content);
    }

    [PrismFact]
    public async Task Records_and_reads_an_erp_entry()
    {
        var check = new RecordErpEntryRequestChecksInner("Supplier", RecordErpEntryRequestChecksInner.ResultEnum.Verified, expected: "10442", shown: "10442");
        var answer = await _client.ShipmentActions.RecordErpEntryAsync("shp_812", new RecordErpEntryRequest(Guid.NewGuid(), "figures", DateTimeOffset.UtcNow, "OFFICE-PC-2", new List<RecordErpEntryRequestChecksInner> { check }));
        // Prism answers with the first of the two.
        var recorded = answer.Created() ?? answer.Ok();
        var read = (await _client.Shipments.GetErpEntryAsync("shp_812", recorded!.Id)).Ok();

        Assert.StartsWith("ere_", read!.Id);
        Assert.NotEmpty(read.Checks);
    }

    [PrismFact]
    public async Task Reads_the_organization()
    {
        var organization = (await _client.Organization.GetOrganizationAsync()).Ok();

        Assert.StartsWith("org_", organization!.Id);
        Assert.Equal(organization.Sandbox, await _client.IsSandboxAsync());
    }

    [PrismFact]
    public async Task A_404_is_a_typed_exception_with_a_request_id()
    {
        var error = await Assert.ThrowsAsync<NotFoundException>(() => _client.Shipments.GetShipmentAsync("shp_404"));

        Assert.Equal("resource_missing", error.Code);
        Assert.False(string.IsNullOrEmpty(error.Message));
        Assert.False(string.IsNullOrEmpty(error.RequestId));
    }

    // The sync helpers: the mock answers every product lookup with its one example product and every
    // company lookup with its one example company, whatever the filter. That is enough to check that the
    // lookup parameters and the PATCH and alias bodies the helpers build pass the spec's validation.
    // Creating cannot be exercised (the mock never answers an empty lookup), so the unit tests cover it.
    [PrismFact]
    public async Task Syncs_an_article_that_differs_with_a_body_the_spec_accepts()
    {
        var result = await _client.SyncProductAsync(new ErpProduct
        {
            Sku = "AVO-HASS-4KG",
            Description = "Hass avocado, 4 kg box (renamed)",
            ErpArticleNumber = "11049",
            ErpSubArticleNumber = "21",
            Produce = "avocado",
            OriginCountry = "PE",
        });

        Assert.Equal(ErpSyncOutcome.Updated, result.Outcome);
        Assert.Null(result.Error);
        Assert.StartsWith("prd_", result.Product!.Id);
    }

    [PrismFact]
    public async Task Syncs_a_company_alias_with_a_body_the_spec_accepts()
    {
        var result = await _client.SyncCompanyAsync(new ErpCompany
        {
            ErpCode = "S-1042",
            Role = ErpCompanyRole.Supplier,
            Aliases = new[] { "Example Fruit" },
        });

        // The mock answers the alias POST with the example company, whose aliases did not grow: Unchanged. A body
        // the spec refused would be a 422 and a Failed result.
        Assert.Equal(ErpSyncOutcome.Unchanged, result.Outcome);
        Assert.Null(result.Error);
        Assert.StartsWith("cmp_", result.Company!.Id);
    }

    // Not checked here: upload_document, create_erp_form_reading and add_erp_entry_picture. Prism 5 throws while parsing the multipart body
    // .NET writes (see docs/sdk.md in the Trackberry repository). The unit tests check the
    // body is sent (and sent again on a retry); no test checks it against the real API yet.

    /// <summary>Asks Prism for the documented 404 on <c>shp_404</c>.</summary>
    private sealed class PreferHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/shp_404"))
                request.Headers.Add("Prefer", "code=404");
            return base.SendAsync(request, cancellationToken);
        }
    }
}
