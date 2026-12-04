using System.Net;
using System.Net.Http.Headers;
using Trackberry.Tests.Support;
using Trackberry.Webhooks;
using Xunit;

namespace Trackberry.Tests;

/// <summary>Timeouts, bodies that fail mid-read, cancellation during a wait, and option checks.</summary>
public class ReviewFollowUpTests
{
    private static string Shipment => Spec.Example("/shipments/{id}", "get");

    [Fact]
    public async Task A_try_that_hangs_is_cut_by_the_timeout_and_retried()
    {
        var fake = new FakeHandler()
            .AnswerAsync(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("unreachable");
            })
            .Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake, configure: o => o.Timeout = TimeSpan.FromMilliseconds(50));

        var shipment = (await client.Shipments.GetShipmentAsync("shp_812")).Ok();

        Assert.NotNull(shipment);
        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task Tries_that_keep_hanging_end_in_a_TimeoutException()
    {
        var fake = new FakeHandler();
        for (var i = 0; i < 2; i++)
            fake.AnswerAsync(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("unreachable");
            });
        using var client = Clients.Make(fake, configure: o =>
        {
            o.Timeout = TimeSpan.FromMilliseconds(50);
            o.MaxRetries = 1;
        });

        await Assert.ThrowsAsync<TimeoutException>(() => client.Shipments.GetShipmentAsync("shp_812"));

        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task A_body_that_stalls_after_the_headers_is_cut_by_the_timeout()
    {
        var fake = new FakeHandler()
            .Answer(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new FailingContent(stall: true) })
            .Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake, configure: o => o.Timeout = TimeSpan.FromMilliseconds(50));

        await client.Shipments.GetShipmentAsync("shp_812");

        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task A_connection_dropped_mid_body_is_retried()
    {
        var fake = new FakeHandler()
            .Answer(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new FailingContent(stall: false) })
            .Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake);

        var shipment = (await client.Shipments.GetShipmentAsync("shp_812")).Ok();

        Assert.NotNull(shipment);
        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task The_body_keeps_its_content_headers()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake);

        var response = await client.Shipments.GetShipmentAsync("shp_812");

        Assert.Equal("application/json", response.ContentHeaders.ContentType?.MediaType);
    }

    [Fact]
    public async Task An_http_date_retry_after_is_honoured()
    {
        var delays = new List<TimeSpan>();
        var fake = new FakeHandler()
            .Json(HttpStatusCode.ServiceUnavailable, "{}", r => r.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(10)))
            .Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake, delays);

        await client.Shipments.GetShipmentAsync("shp_812");

        var wait = Assert.Single(delays);
        Assert.InRange(wait.TotalSeconds, 7, 10.5);
    }

    [Fact]
    public async Task Cancelling_during_the_wait_stops_the_retries()
    {
        using var cancel = new CancellationTokenSource();
        var fake = new FakeHandler().Json(HttpStatusCode.ServiceUnavailable, "{}");
        using var client = new TrackberryClient(new TrackberryOptions { ApiToken = Clients.Token, HttpMessageHandler = fake }, retries =>
            retries.Delay = (_, ct) =>
            {
                cancel.Cancel();
                return Task.Delay(Timeout.Infinite, ct);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Shipments.GetShipmentAsync("shp_812", cancellationToken: cancel.Token));

        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task ListAll_hands_its_token_to_the_page_call()
    {
        using var cancel = new CancellationTokenSource();
        var fake = new FakeHandler().AnswerAsync(async (_, ct) =>
        {
            cancel.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        });
        using var client = Clients.Make(fake);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in client.ListAllAsync((after, ct) => client.Shipments.ListShipmentsAsync(startingAfter: after, cancellationToken: ct), cancel.Token)) { }
        });
    }

    [Fact]
    public async Task ListAll_stops_on_a_cursor_cycle()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, Spec.Page("/shipments", new[] { Spec.Item("/shipments", "id", "shp_9") }, hasMore: true))
            .Json(HttpStatusCode.OK, Spec.Page("/shipments", new[] { Spec.Item("/shipments", "id", "shp_8") }, hasMore: true))
            .Json(HttpStatusCode.OK, Spec.Page("/shipments", new[] { Spec.Item("/shipments", "id", "shp_9") }, hasMore: true));
        using var client = Clients.Make(fake);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in client.ListAllAsync((after, ct) => client.Shipments.ListShipmentsAsync(startingAfter: after, cancellationToken: ct))) { }
        });
        Assert.Equal(3, fake.Requests.Count);
    }

    [Fact]
    public async Task A_token_with_a_trailing_newline_is_trimmed_and_not_kept_on_the_options()
    {
        var fake = new FakeHandler().Json(HttpStatusCode.OK, Shipment);
        using var client = Clients.Make(fake, configure: o => o.ApiToken = Clients.Token + "\n");

        await client.Shipments.GetShipmentAsync("shp_812");

        Assert.Equal($"Bearer {Clients.Token}", fake.Requests.Single().Header("Authorization"));
        Assert.Null(client.Options.ApiToken);
    }

    [Theory]
    [InlineData("tb_with space")]
    [InlineData("   ")]
    public void A_malformed_token_is_refused_up_front(string token)
    {
        Assert.Throws<ArgumentException>(() => new TrackberryClient(new TrackberryOptions { ApiToken = token }));
    }

    [Fact]
    public void Bad_options_are_refused_up_front()
    {
        Assert.Throws<ArgumentException>(() => new TrackberryClient(new TrackberryOptions { ApiToken = Clients.Token, MaxRetries = -1 }));
        Assert.Throws<ArgumentException>(() => new TrackberryClient(new TrackberryOptions { ApiToken = Clients.Token, Timeout = TimeSpan.Zero }));
        Assert.Throws<ArgumentException>(() => new TrackberryClient(new TrackberryOptions { ApiToken = Clients.Token, MaxRetryDelay = TimeSpan.FromSeconds(-1) }));
        Assert.Throws<ArgumentException>(() => new TrackberryClient(new TrackberryOptions { ApiToken = Clients.Token, BaseUrl = new Uri("/api/v1", UriKind.Relative) }));
        using var infinite = new TrackberryClient(new TrackberryOptions { ApiToken = Clients.Token, Timeout = Timeout.InfiniteTimeSpan });
    }

    [Fact]
    public void A_test_delivery_says_so()
    {
        const string secret = "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw";
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        const string payload = "{\"id\":\"evt_1\",\"type\":\"shipment.erp_ready\",\"livemode\":true,\"test\":true}";

        var verified = Webhook.Verify(payload, "msg_1", now.ToString(), Webhook.Sign(secret, "msg_1", now, payload), secret);

        Assert.True(verified.Test);
        Assert.True(verified.Livemode);
    }

    /// <summary>A body that fails after the headers: a dropped connection, or one that stalls until cancelled.</summary>
    private sealed class FailingContent(bool stall) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            await SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(new byte[] { (byte)'{' }, cancellationToken);
            if (stall)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new IOException("connection reset by peer");
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
