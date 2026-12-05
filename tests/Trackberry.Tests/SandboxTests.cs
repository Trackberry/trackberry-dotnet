using Trackberry.Model;
using Xunit;

namespace Trackberry.Tests;

/// <summary>Runs only with <c>TRACKBERRY_SANDBOX_TOKEN</c>, a token of a sandbox organization.</summary>
public sealed class SandboxFactAttribute : FactAttribute
{
    public SandboxFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TRACKBERRY_SANDBOX_TOKEN")))
            Skip = "TRACKBERRY_SANDBOX_TOKEN is not set.";
    }
}

/// <summary>
/// The SDK against the real API, as a sandbox organization: what the mock cannot show (the
/// server's real answers). Read-only, and it refuses to run with a live organization's token.
/// CI runs it on main when the secret is set (ci.yml).
/// </summary>
[Trait("Category", "Sandbox")]
public class SandboxTests : IDisposable
{
    private readonly TrackberryClient _client = new(new TrackberryOptions
    {
        ApiToken = Environment.GetEnvironmentVariable("TRACKBERRY_SANDBOX_TOKEN"),
        BaseUrl = new Uri(Environment.GetEnvironmentVariable("TRACKBERRY_SANDBOX_BASE_URL") ?? "https://trackberry.com/api/v1"),
    });

    public void Dispose() => _client.Dispose();

    [SandboxFact]
    public async Task Reads_shipments_and_their_erp_consignments()
    {
        Assert.True(await _client.IsSandboxAsync(), "TRACKBERRY_SANDBOX_TOKEN must belong to a sandbox organization.");

        var shipments = new List<Shipment>();
        await foreach (var shipment in _client.ListAllAsync((after, ct) => _client.Shipments.ListShipmentsAsync(limit: 10, startingAfter: after, cancellationToken: ct)))
        {
            shipments.Add(shipment);
            if (shipments.Count == 25) break;
        }
        Assert.NotEmpty(shipments);

        var shipped = (await _client.Shipments.GetShipmentAsync(shipments[0].Id)).Ok();
        Assert.Equal(shipments[0].Id, shipped!.Id);

        var ready = (await _client.Shipments.ListShipmentsAsync(erpStatus: new List<string> { "ready", "exported", "changed_since_export" }, limit: 3)).Ok()!;
        foreach (var shipment in ready.Data)
        {
            var consignment = (await _client.Shipments.GetErpConsignmentAsync(shipment.Id)).Ok();
            Assert.False(string.IsNullOrEmpty(consignment!.FiguresVersion));
        }
    }

    [SandboxFact]
    public async Task A_missing_shipment_is_a_typed_404_with_a_request_id()
    {
        var error = await Assert.ThrowsAsync<NotFoundException>(() => _client.Shipments.GetShipmentAsync("shp_999999999"));

        Assert.Equal("resource_missing", error.Code);
        Assert.False(string.IsNullOrEmpty(error.RequestId));
    }
}
