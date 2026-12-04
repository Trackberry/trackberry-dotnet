using System.Net;
using Trackberry.Client;
using Trackberry.Model;
using Trackberry.Tests.Support;
using Xunit;

namespace Trackberry.Tests;

public class RetryTests
{
    private static string Shipment => Spec.Example("/shipments/{id}", "get");
    private static string Export => Spec.Example("/shipments/{shipment_id}/erp_export", "post");

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task A_get_is_retried_on_a_retryable_status(HttpStatusCode status)
    {
        var fake = new FakeHandler().Json(status, "{}").Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake);

        var shipment = (await client.Shipments.GetShipmentAsync("shp_812")).Ok();

        Assert.NotNull(shipment);
        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task A_get_is_retried_after_a_connection_failure()
    {
        var fake = new FakeHandler().Throw(new HttpRequestException("connection refused")).Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake);

        await client.Shipments.GetShipmentAsync("shp_812");

        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task Waits_retry_after_when_the_answer_has_it()
    {
        var delays = new List<TimeSpan>();
        var fake = new FakeHandler()
            .Error(HttpStatusCode.TooManyRequests, "rate_limit_error", "rate_limited", configure: r => Clients.RetryAfter(r, 7))
            .Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake, delays);

        await client.Shipments.GetShipmentAsync("shp_812");

        Assert.Equal(new[] { TimeSpan.FromSeconds(7) }, delays);
    }

    [Fact]
    public async Task Backs_off_exponentially_with_full_jitter_and_gives_up_after_three_retries()
    {
        var delays = new List<TimeSpan>();
        var fake = new FakeHandler();
        for (var i = 0; i < 4; i++)
            fake.Json(HttpStatusCode.ServiceUnavailable, "<html>busy</html>");
        using var client = Clients.Make(fake, delays, jitter: 0.5);

        var error = await Assert.ThrowsAsync<TrackberryException>(() => client.Shipments.GetShipmentAsync("shp_812"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.Equal(4, fake.Requests.Count);
        // Half of 0.5 s, 1 s, 2 s.
        Assert.Equal(new[] { 250.0, 500.0, 1000.0 }, delays.Select(d => d.TotalMilliseconds));
    }

    [Fact]
    public void The_backoff_is_capped()
    {
        var handler = new Trackberry.Http.RetryHandler(10, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(100)) { Random = () => 0.999999 };

        Assert.True(handler.Backoff(0) <= TimeSpan.FromMilliseconds(500));
        Assert.True(handler.Backoff(2) <= TimeSpan.FromSeconds(2));
        Assert.True(handler.Backoff(9) <= TimeSpan.FromSeconds(30));
        Assert.True(handler.Backoff(9) > TimeSpan.FromSeconds(29));
    }

    [Fact]
    public async Task A_retry_after_longer_than_the_cap_is_not_waited_for()
    {
        var delays = new List<TimeSpan>();
        var fake = new FakeHandler()
            .Error(HttpStatusCode.TooManyRequests, "rate_limit_error", "rate_limited", "Too many requests", configure: r => Clients.RetryAfter(r, 120));
        using var client = Clients.Make(fake, delays);

        var error = await Assert.ThrowsAsync<RateLimitException>(() => client.Shipments.GetShipmentAsync("shp_812"));

        Assert.Equal(TimeSpan.FromSeconds(120), error.RetryAfter);
        Assert.Equal("rate_limited", error.Code);
        Assert.Single(fake.Requests);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task MaxRetries_zero_turns_retries_off()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.BadGateway, "{}");
        using var client = Clients.Make(fake, configure: o => o.MaxRetries = 0);

        await Assert.ThrowsAsync<TrackberryException>(() => client.Shipments.GetShipmentAsync("shp_812"));

        Assert.Single(fake.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "invalid_request_error", "invalid_parameter")]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_error", "invalid_token")]
    [InlineData(HttpStatusCode.NotFound, "not_found_error", "resource_missing")]
    [InlineData(HttpStatusCode.InternalServerError, "invalid_request_error", "whatever")]
    public async Task Other_errors_are_not_retried(HttpStatusCode status, string type, string code)
    {
        var fake = new FakeHandler().Error(status, type, code);
        using var client = Clients.Make(fake);

        await Assert.ThrowsAnyAsync<TrackberryException>(() => client.Shipments.GetShipmentAsync("shp_812"));

        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task A_write_is_retried_with_the_same_automatic_idempotency_key()
    {
        var fake = new FakeHandler()
            .Throw(new HttpRequestException("connection reset"))
            .Json(HttpStatusCode.BadGateway, "{}")
            .Json(HttpStatusCode.OK, Export);
        using var client = Clients.Make(fake);

        var export = (await client.ShipmentActions.RecordErpExportAsync("shp_812", new RecordErpExportRequest("fv_1"))).Ok();

        Assert.NotNull(export);
        Assert.Equal(3, fake.Requests.Count);
        var key = fake.Requests[0].Header("Idempotency-Key");
        Assert.True(Guid.TryParse(key, out _), $"not a UUID: {key}");
        Assert.All(fake.Requests, request => Assert.Equal(key, request.Header("Idempotency-Key")));
        Assert.All(fake.Requests, request => Assert.Contains("\"figures_version\":\"fv_1\"", request.Body));
    }

    [Fact]
    public async Task Each_write_gets_its_own_key()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, Export).Json(HttpStatusCode.OK, Export);
        using var client = Clients.Make(fake);

        await client.ShipmentActions.RecordErpExportAsync("shp_812", new RecordErpExportRequest("fv_1"));
        await client.ShipmentActions.RecordErpExportAsync("shp_812", new RecordErpExportRequest("fv_1"));

        Assert.NotEqual(fake.Requests[0].Header("Idempotency-Key"), fake.Requests[1].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task A_key_the_caller_gives_is_kept()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.ServiceUnavailable, "{}").Json(HttpStatusCode.OK, Export);
        using var client = Clients.Make(fake);

        await client.ShipmentActions.RecordErpExportAsync("shp_812", new RecordErpExportRequest("fv_1"), idempotencyKey: "export-shp_812-fv_1");

        Assert.All(fake.Requests, request => Assert.Equal("export-shp_812-fv_1", request.Header("Idempotency-Key")));
    }

    [Fact]
    public async Task An_upload_without_a_key_gets_none_and_is_not_retried()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.ServiceUnavailable, "{}");
        using var client = Clients.Make(fake);
        using var file = new MemoryStream(new byte[] { 1, 2, 3 });

        await Assert.ThrowsAsync<TrackberryException>(() => client.Documents.UploadDocumentAsync(new FileParameter(file, "sheet.pdf", "application/pdf")));

        Assert.Single(fake.Requests);
        Assert.Null(fake.Requests[0].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task An_upload_with_a_key_is_retried_and_its_body_sent_again()
    {
        var upload = Spec.Example("/documents", "post", "201");
        var fake = new FakeHandler().Json(HttpStatusCode.ServiceUnavailable, "{}").Json(HttpStatusCode.Created, upload);
        using var client = Clients.Make(fake);
        using var file = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("the file's bytes"));

        await client.Documents.UploadDocumentAsync(new FileParameter(file, "sheet.pdf", "application/pdf"), idempotencyKey: "line-42");

        Assert.Equal(2, fake.Requests.Count);
        Assert.All(fake.Requests, request => Assert.Contains("the file's bytes", request.Body));
        Assert.All(fake.Requests, request => Assert.Equal("line-42", request.Header("Idempotency-Key")));
    }

    [Fact]
    public async Task A_simulation_gets_no_automatic_key()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.BadGateway, "{}");
        using var client = Clients.Make(fake);

        await Assert.ThrowsAsync<TrackberryException>(() =>
            client.ErpSandbox.SimulateShipmentEventAsync("shp_812", new SimulateShipmentEventRequest(SimulateShipmentEventRequest.TypeEnum.EtaChange)));

        Assert.Single(fake.Requests);
        Assert.Null(fake.Requests[0].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task Track_shipment_sends_the_callers_key_and_is_retried()
    {
        var tracked = Spec.Example("/shipments", "post");
        var fake = new FakeHandler().Json(HttpStatusCode.GatewayTimeout, "{}").Json(HttpStatusCode.OK, tracked);
        using var client = Clients.Make(fake);

        await client.Shipments.TrackShipmentAsync("my-key", new TrackShipmentRequest("MSCU1234565"));

        Assert.Equal(2, fake.Requests.Count);
        Assert.All(fake.Requests, request => Assert.Equal("my-key", request.Header("Idempotency-Key")));
    }

    [Fact]
    public async Task A_409_idempotency_key_in_progress_is_retried()
    {
        var fake = new FakeHandler()
            .Error(HttpStatusCode.Conflict, "invalid_request_error", "idempotency_key_in_progress")
            .Json(HttpStatusCode.OK, Export);
        using var client = Clients.Make(fake);

        await client.ShipmentActions.RecordErpExportAsync("shp_812", new RecordErpExportRequest("fv_1"));

        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task Another_409_is_not_retried()
    {
        var fake = new FakeHandler().Error(HttpStatusCode.Conflict, "invalid_request_error", "unknown_figures_version");
        using var client = Clients.Make(fake);

        var error = await Assert.ThrowsAsync<InvalidRequestException>(() =>
            client.ShipmentActions.RecordErpExportAsync("shp_812", new RecordErpExportRequest("fv_old")));

        Assert.Equal("unknown_figures_version", error.Code);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task A_try_that_times_out_is_retried_then_reported_as_a_timeout()
    {
        var fake = new FakeHandler();
        for (var i = 0; i < 2; i++)
            fake.Answer(_ => throw new TaskCanceledException("the try's token fired"));
        using var client = Clients.Make(fake, configure: o => o.MaxRetries = 1);

        await Assert.ThrowsAsync<TimeoutException>(() => client.Shipments.GetShipmentAsync("shp_812"));

        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task The_callers_cancellation_is_not_retried()
    {
        using var cancel = new CancellationTokenSource();
        var fake = new FakeHandler().Answer(_ =>
        {
            cancel.Cancel();
            throw new TaskCanceledException();
        });
        using var client = Clients.Make(fake);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Shipments.GetShipmentAsync("shp_812", cancellationToken: cancel.Token));

        Assert.Single(fake.Requests);
    }
}
