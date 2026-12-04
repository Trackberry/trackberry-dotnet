using System.Net;
using Trackberry.Model;
using Trackberry.Tests.Support;
using Xunit;

namespace Trackberry.Tests;

public class ErrorTests
{
    [Fact]
    public async Task A_404_is_a_NotFoundException_with_the_api_error()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.NotFound, Spec.Example("/shipments/{id}", "get", "404"));
        using var client = Clients.Make(fake);

        var error = await Assert.ThrowsAsync<NotFoundException>(() => client.Shipments.GetShipmentAsync("shp_999999"));

        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
        Assert.Equal("not_found_error", error.Type);
        Assert.Equal("resource_missing", error.Code);
        Assert.Equal("No such shipment: 'shp_999999'", error.Message);
        Assert.Null(error.Param);
        Assert.Equal("req_1", error.RequestId);
        Assert.Contains("resource_missing", error.ResponseBody);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_error", "invalid_token", typeof(AuthenticationException))]
    [InlineData(HttpStatusCode.Forbidden, "permission_error", "insufficient_scope", typeof(PermissionException))]
    [InlineData(HttpStatusCode.BadRequest, "invalid_request_error", "invalid_parameter", typeof(InvalidRequestException))]
    [InlineData(HttpStatusCode.BadRequest, "invalid_request_error", "idempotency_key_reused", typeof(IdempotencyException))]
    public async Task The_error_type_picks_the_exception(HttpStatusCode status, string type, string code, Type expected)
    {
        var fake = new FakeHandler().Error(status, type, code, "Nope", param: "limit");
        using var client = Clients.Make(fake);

        var error = await Assert.ThrowsAnyAsync<TrackberryException>(() => client.Shipments.GetShipmentAsync("shp_812"));

        Assert.IsType(expected, error);
        Assert.Equal(code, error.Code);
        Assert.Equal("limit", error.Param);
        Assert.Equal("Nope", error.Message);
    }

    [Fact]
    public async Task A_response_too_large_for_the_idempotency_store_points_at_the_object()
    {
        var fake = new FakeHandler().Error(HttpStatusCode.Conflict, "invalid_request_error", "idempotency_response_too_large",
            configure: r => r.Headers.Location = new Uri("https://trackberry.com/api/v1/shipments/shp_812/erp_consignment"));
        using var client = Clients.Make(fake);

        var error = await Assert.ThrowsAsync<IdempotencyException>(() =>
            client.ShipmentActions.RecordErpExportAsync("shp_812", new RecordErpExportRequest("fv_1")));

        Assert.Equal("https://trackberry.com/api/v1/shipments/shp_812/erp_consignment", error.Location);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task A_code_the_sdk_does_not_know_is_kept_as_it_is()
    {
        var fake = new FakeHandler().Error(HttpStatusCode.BadRequest, "invalid_request_error", "brand_new_code_from_2030");
        using var client = Clients.Make(fake);

        var error = await Assert.ThrowsAsync<InvalidRequestException>(() => client.Shipments.GetShipmentAsync("shp_812"));

        Assert.Equal("brand_new_code_from_2030", error.Code);
    }

    [Fact]
    public async Task A_body_that_is_not_the_apis_falls_back_on_the_status()
    {
        var fake = new FakeHandler();
        for (var i = 0; i < 4; i++)
            fake.Answer(_ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>bad gateway</html>"), ReasonPhrase = "Bad Gateway" });
        using var client = Clients.Make(fake);

        var error = await Assert.ThrowsAsync<TrackberryException>(() => client.Shipments.GetShipmentAsync("shp_812"));

        Assert.Equal(HttpStatusCode.BadGateway, error.StatusCode);
        Assert.Null(error.Code);
        Assert.Null(error.Type);
        Assert.Equal("The API answered 502 Bad Gateway", error.Message);
        Assert.Equal("<html>bad gateway</html>", error.ResponseBody);
    }

    [Fact]
    public async Task A_bare_401_is_still_an_authentication_error()
    {
        var fake = new FakeHandler().Answer(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var client = Clients.Make(fake);

        await Assert.ThrowsAsync<AuthenticationException>(() => client.Shipments.GetShipmentAsync("shp_812"));
    }

    [Fact]
    public async Task A_write_error_is_an_exception_too()
    {
        var fake = new FakeHandler().Error(HttpStatusCode.BadRequest, "invalid_request_error", "figures_version_required", param: "figures_version");
        using var client = Clients.Make(fake);

        var error = await Assert.ThrowsAsync<InvalidRequestException>(() =>
            client.ShipmentActions.RecordErpExportAsync("shp_812", new RecordErpExportRequest("")));

        Assert.Equal("figures_version", error.Param);
    }
}
