using System.Net;
using System.Web;
using Trackberry.Model;
using Trackberry.Tests.Support;
using Xunit;

namespace Trackberry.Tests;

public class PaginationTests
{
    [Fact]
    public async Task ListAll_follows_starting_after_while_has_more()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, Spec.Page("/shipments", new[] { Spec.Item("/shipments", "id", "shp_9"), Spec.Item("/shipments", "id", "shp_8") }, hasMore: true))
            .Json(HttpStatusCode.OK, Spec.Page("/shipments", new[] { Spec.Item("/shipments", "id", "shp_7") }, hasMore: false));
        using var client = Clients.Make(fake);

        var ids = new List<string>();
        await foreach (var shipment in client.ListAllAsync((after, ct) =>
            client.Shipments.ListShipmentsAsync(erpStatus: new List<string> { "ready", "changed_since_export" }, limit: 2, startingAfter: after, cancellationToken: ct)))
            ids.Add(shipment.Id);

        Assert.Equal(new[] { "shp_9", "shp_8", "shp_7" }, ids);
        Assert.Equal(2, fake.Requests.Count);
        var first = HttpUtility.ParseQueryString(fake.Requests[0].Uri.Query);
        var second = HttpUtility.ParseQueryString(fake.Requests[1].Uri.Query);
        Assert.Null(first["starting_after"]);
        Assert.Equal("shp_8", second["starting_after"]);
        Assert.Equal("ready,changed_since_export", second["erp_status"]);
        Assert.Equal("2", second["limit"]);
    }

    [Fact]
    public async Task ListAll_reads_one_page_when_there_is_no_more()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, Spec.Page("/companies", new[] { Spec.Item("/companies", "id", "cmp_1") }, hasMore: false));
        using var client = Clients.Make(fake);

        var companies = new List<Company>();
        await foreach (var company in client.ListAllAsync((after, ct) => client.Companies.ListCompaniesAsync(startingAfter: after, cancellationToken: ct)))
            companies.Add(company);

        Assert.Single(companies);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task ListAll_pages_tariffs_by_key()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, Spec.Page("/free_time_tariffs", new[] { Spec.Item("/free_time_tariffs", "key", "maersk-es-1") }, hasMore: true))
            .Json(HttpStatusCode.OK, Spec.Page("/free_time_tariffs", Array.Empty<System.Text.Json.Nodes.JsonNode>(), hasMore: false));
        using var client = Clients.Make(fake);

        var count = 0;
        await foreach (var _ in client.ListAllAsync((after, ct) => client.FreeTime.ListFreeTimeTariffsAsync(startingAfter: after, cancellationToken: ct)))
            count++;

        Assert.Equal(1, count);
        Assert.Equal("maersk-es-1", HttpUtility.ParseQueryString(fake.Requests[1].Uri.Query)["starting_after"]);
    }

    [Fact]
    public async Task ListAll_stops_rather_than_loop_on_a_page_that_repeats()
    {
        var page = Spec.Page("/shipments", new[] { Spec.Item("/shipments", "id", "shp_5") }, hasMore: true);
        var fake = new FakeHandler().Json(HttpStatusCode.OK, page).Json(HttpStatusCode.OK, page);
        using var client = Clients.Make(fake);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in client.ListAllAsync((after, ct) => client.Shipments.ListShipmentsAsync(startingAfter: after, cancellationToken: ct))) { }
        });
    }

    [Fact]
    public async Task ListAll_stops_when_the_caller_stops()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, Spec.Page("/shipments", new[] { Spec.Item("/shipments", "id", "shp_9"), Spec.Item("/shipments", "id", "shp_8") }, hasMore: true));
        using var client = Clients.Make(fake);

        await foreach (var shipment in client.ListAllAsync((after, ct) => client.Shipments.ListShipmentsAsync(startingAfter: after, cancellationToken: ct)))
            break;

        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task An_error_on_a_later_page_is_thrown()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, Spec.Page("/shipments", new[] { Spec.Item("/shipments", "id", "shp_9") }, hasMore: true))
            .Error(HttpStatusCode.BadRequest, "invalid_request_error", "invalid_parameter", param: "starting_after");
        using var client = Clients.Make(fake);

        var seen = 0;
        var error = await Assert.ThrowsAsync<InvalidRequestException>(async () =>
        {
            await foreach (var _ in client.ListAllAsync((after, ct) => client.Shipments.ListShipmentsAsync(startingAfter: after, cancellationToken: ct)))
                seen++;
        });

        Assert.Equal(1, seen);
        Assert.Equal("starting_after", error.Param);
    }
}
