using System.Net;
using Trackberry.Model;
using Trackberry.Tests.Support;
using Xunit;

namespace Trackberry.Tests;

public class HeaderTests
{
    private static string Shipment => Spec.Example("/shipments/{id}", "get");

    [Fact]
    public async Task Every_request_carries_the_token_the_pinned_version_and_the_user_agent()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake);

        await client.Shipments.GetShipmentAsync("shp_812");

        var request = fake.Requests.Single();
        Assert.Equal($"Bearer {Clients.Token}", request.Header("Authorization"));
        Assert.Equal(TrackberryClient.ApiVersion, request.Header("Trackberry-Version"));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", TrackberryClient.ApiVersion);
        Assert.Equal(TrackberryClient.UserAgent, request.Header("User-Agent"));
        // Semantic version: 0.1.0 from the csproj here, the tag without its "v" in a release.
        Assert.Matches(@"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-(0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)(\.(0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*))*)?$", TrackberryClient.SdkVersion);
        Assert.Equal("https://trackberry.com/api/v1/shipments/shp_812", request.Uri.ToString());
        Assert.Null(request.Header("Idempotency-Key"));
    }

    [Fact]
    public async Task The_pinned_version_can_be_overridden_or_left_out()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, Shipment).Json(HttpStatusCode.OK, Shipment);
        using (var client = Clients.Make(fake, configure: o => o.ApiVersion = "2026-01-15"))
            await client.Shipments.GetShipmentAsync("shp_812");
        using (var client = Clients.Make(fake, configure: o => o.ApiVersion = null))
            await client.Shipments.GetShipmentAsync("shp_812");

        Assert.Equal("2026-01-15", fake.Requests[0].Header("Trackberry-Version"));
        Assert.Null(fake.Requests[1].Header("Trackberry-Version"));
    }

    [Fact]
    public async Task A_version_given_for_one_call_wins()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake);

        await client.Shipments.GetShipmentAsync("shp_812", trackberryVersion: "2026-02-02");

        Assert.Equal("2026-02-02", fake.Requests.Single().Header("Trackberry-Version"));
    }

    [Fact]
    public async Task The_token_comes_from_the_environment_when_not_given()
    {
        var before = Environment.GetEnvironmentVariable(TrackberryOptions.TokenEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(TrackberryOptions.TokenEnvironmentVariable, "tb_fromenv");
            var fake = new FakeHandler().Json(HttpStatusCode.OK, Shipment);
            using var client = Clients.Make(fake, configure: o => o.ApiToken = null);

            await client.Shipments.GetShipmentAsync("shp_812");

            Assert.Equal("Bearer tb_fromenv", fake.Requests.Single().Header("Authorization"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(TrackberryOptions.TokenEnvironmentVariable, before);
        }
    }

    [Fact]
    public void No_token_at_all_is_refused_up_front()
    {
        var before = Environment.GetEnvironmentVariable(TrackberryOptions.TokenEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(TrackberryOptions.TokenEnvironmentVariable, null);
            Assert.Throws<ArgumentException>(() => new TrackberryClient(new TrackberryOptions()));
        }
        finally
        {
            Environment.SetEnvironmentVariable(TrackberryOptions.TokenEnvironmentVariable, before);
        }
    }

    [Fact]
    public async Task A_base_url_with_a_path_is_kept()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, Spec.Example("/shipments/{shipment_id}/erp_export", "post"));
        using var client = Clients.Make(fake, configure: o => o.BaseUrl = new Uri("http://127.0.0.1:4010/proxy/api/v1"));

        await client.ShipmentActions.RecordErpExportAsync("shp_812", new RecordErpExportRequest("fv_1"));

        var request = fake.Requests.Single();
        Assert.Equal("http://127.0.0.1:4010/proxy/api/v1/shipments/shp_812/erp_export", request.Uri.ToString());
        Assert.NotNull(request.Header("Idempotency-Key"));
    }

    [Fact]
    public async Task A_file_download_asks_for_the_file()
    {
        var fake = new FakeHandler().Answer(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[] { 37, 80, 68, 70 }) { Headers = { ContentType = new("application/pdf") } },
        });
        using var client = Clients.Make(fake);

        var response = await client.Documents.DownloadDocumentFileAsync("doc_1");

        Assert.Equal("application/octet-stream, application/json", fake.Requests.Single().Header("Accept"));
        Assert.True(response.IsOk);
    }

    [Fact]
    public async Task The_replay_headers_are_exposed()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, Spec.Example("/shipments/{shipment_id}/erp_export", "post"), r =>
        {
            r.Headers.Add("Idempotent-Replayed", "true");
            r.Headers.Add("Original-Request-Id", "req_first");
            r.Headers.Add("Trackberry-Version", "2026-10-01");
        });
        using var client = Clients.Make(fake);

        var response = await client.ShipmentActions.RecordErpExportAsync("shp_812", new RecordErpExportRequest("fv_1"));

        Assert.True(response.IsIdempotentReplay());
        Assert.Equal("req_first", response.OriginalRequestId());
        Assert.Equal("req_1", response.RequestId());
        Assert.Equal("2026-10-01", response.ApiVersion());
    }

    [Fact]
    public async Task A_first_answer_is_not_a_replay()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake);

        var response = await client.Shipments.GetShipmentAsync("shp_812");

        Assert.False(response.IsIdempotentReplay());
        Assert.Null(response.OriginalRequestId());
    }

    [Fact]
    public async Task Sandbox_is_read_once_from_the_organization()
    {
        var organization = Spec.ExampleNode("/organization", "get");
        organization["sandbox"] = true;
        var fake = new FakeHandler().Json(HttpStatusCode.OK, organization.ToJsonString());
        using var client = Clients.Make(fake);

        Assert.True(await client.IsSandboxAsync());
        Assert.True(await client.IsSandboxAsync());
        Assert.Single(fake.Requests);
        Assert.EndsWith("/organization", fake.Requests[0].Uri.AbsolutePath);
    }

    [Fact]
    public async Task A_live_organization_is_not_a_sandbox()
    {
        var organization = Spec.ExampleNode("/organization", "get");
        organization["sandbox"] = false;
        var fake = new FakeHandler().Json(HttpStatusCode.OK, organization.ToJsonString());
        using var client = Clients.Make(fake);

        Assert.False(await client.IsSandboxAsync());
    }
}
