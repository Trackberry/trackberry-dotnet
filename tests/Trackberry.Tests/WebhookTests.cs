using System.Text.Json.Nodes;
using Trackberry.Model;
using Trackberry.Tests.Support;
using Trackberry.Webhooks;
using Xunit;

namespace Trackberry.Tests;

public class WebhookTests
{
    // The Standard Webhooks test vector, the one Webhooks::Signer is tested with in
    // Trackberry (test/services/webhooks/signer_test.rb).
    private const string Secret = "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw";
    private const string Id = "msg_p5jXN8AQM9LWM0D4loKWxJek";
    private const long Timestamp = 1_614_265_330;
    private const string Payload = "{\"test\": 2432232314}";
    private const string Signature = "v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=";

    private static readonly DateTimeOffset SentAt = DateTimeOffset.FromUnixTimeSeconds(Timestamp);

    private static WebhookEvent VerifyAt(DateTimeOffset now, string payload = Payload, string id = Id, string timestamp = "1614265330", string signature = Signature, string secret = Secret) =>
        Webhook.Verify(payload, id, timestamp, signature, secret, Webhook.DefaultTolerance, now);

    [Fact]
    public void Signs_like_Webhooks_Signer()
    {
        Assert.Equal(Signature, Webhook.Sign(Secret, Id, Timestamp, Payload));
    }

    [Fact]
    public void Accepts_the_test_vector()
    {
        var verified = VerifyAt(SentAt);

        Assert.Equal(2432232314, verified.Json.GetProperty("test").GetInt64());
        Assert.Null(verified.Type);
        Assert.Null(verified.Data);
    }

    [Fact]
    public void Accepts_any_matching_signature_among_several()
    {
        var verified = VerifyAt(SentAt, signature: "v1,bm90IHRoaXMgb25l v2,whatever " + Signature);

        Assert.NotNull(verified);
    }

    [Fact]
    public void Accepts_a_secret_without_its_prefix()
    {
        Assert.NotNull(VerifyAt(SentAt, secret: Secret.Substring("whsec_".Length)));
    }

    [Theory]
    [InlineData(-299)]
    [InlineData(299)]
    public void Accepts_a_timestamp_within_tolerance(int seconds)
    {
        Assert.NotNull(VerifyAt(SentAt.AddSeconds(seconds)));
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public void Refuses_a_timestamp_outside_tolerance(int seconds)
    {
        Assert.Throws<WebhookVerificationException>(() => VerifyAt(SentAt.AddSeconds(seconds)));
    }

    [Fact]
    public void Refuses_a_changed_body()
    {
        Assert.Throws<WebhookVerificationException>(() => VerifyAt(SentAt, payload: "{\"test\": 2432232315}"));
    }

    [Fact]
    public void Refuses_another_id()
    {
        Assert.Throws<WebhookVerificationException>(() => VerifyAt(SentAt, id: "msg_other"));
    }

    [Fact]
    public void Refuses_the_wrong_secret()
    {
        Assert.Throws<WebhookVerificationException>(() => VerifyAt(SentAt, secret: "whsec_" + Convert.ToBase64String(new byte[24])));
    }

    [Theory]
    [InlineData("v2,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=")]
    [InlineData("g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=")]
    [InlineData("v1,not base64!")]
    [InlineData("v1,")]
    public void Refuses_signatures_that_are_not_v1_or_not_base64(string signature)
    {
        Assert.Throws<WebhookVerificationException>(() => VerifyAt(SentAt, signature: signature));
    }

    [Theory]
    [InlineData("", "1614265330", Signature)]
    [InlineData(Id, "", Signature)]
    [InlineData(Id, "1614265330", "")]
    [InlineData(Id, "16142.65330", Signature)]
    [InlineData(Id, "-1614265330", Signature)]
    public void Refuses_missing_or_malformed_headers(string id, string timestamp, string signature)
    {
        Assert.Throws<WebhookVerificationException>(() => VerifyAt(SentAt, id: id, timestamp: timestamp, signature: signature));
    }

    [Fact]
    public void Verifies_from_a_header_dictionary_case_insensitively_and_now()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var headers = new Dictionary<string, string>
        {
            ["Webhook-Id"] = Id,
            ["WEBHOOK-TIMESTAMP"] = now.ToString(),
            ["webhook-signature"] = Webhook.Sign(Secret, Id, now, Payload),
        };

        Assert.NotNull(Webhook.Verify(Payload, headers, Secret));
    }

    [Fact]
    public void An_old_delivery_is_refused_with_the_default_tolerance()
    {
        var headers = new Dictionary<string, string>
        {
            ["webhook-id"] = Id,
            ["webhook-timestamp"] = "1614265330",
            ["webhook-signature"] = Signature,
        };

        Assert.Throws<WebhookVerificationException>(() => Webhook.Verify(Payload, headers, Secret));
    }

    [Fact]
    public void Returns_the_event_typed_by_its_type()
    {
        var payload = new JsonObject
        {
            ["id"] = "evt_1",
            ["type"] = "shipment.erp_ready",
            ["created_at"] = "2026-12-04T10:00:00Z",
            ["api_version"] = "2026-10-01",
            ["livemode"] = false,
            ["data"] = new JsonObject
            {
                ["object"] = Spec.ExampleNode("/shipments/{id}", "get"),
                ["previous_attributes"] = new JsonObject(),
                ["erp"] = new JsonObject
                {
                    ["review_status"] = "ready",
                    ["previous_review_status"] = "needs_review",
                    ["figures_version"] = "fv_1",
                    ["changes_since_export"] = new JsonArray(),
                },
            },
        }.ToJsonString();
        var signature = Webhook.Sign(Secret, "msg_1", Timestamp, payload);

        var verified = Webhook.Verify(payload, "msg_1", Timestamp.ToString(), signature, Secret, Webhook.DefaultTolerance, SentAt);

        Assert.Equal("evt_1", verified.Id);
        Assert.Equal("shipment.erp_ready", verified.Type);
        Assert.Equal("2026-10-01", verified.ApiVersion);
        Assert.False(verified.Livemode);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero), verified.CreatedAt);
        var ready = Assert.IsType<ShipmentErpReadyRequest>(verified.Data);
        Assert.Equal("fv_1", ready.Data.Erp.FiguresVersion);
        Assert.Equal(ready.Data.Object.Id, verified.As<ShipmentErpReadyRequest>().Data.Object.Id);
    }

    [Fact]
    public void Every_event_in_the_spec_has_a_model()
    {
        var types = Spec.WebhookTypes.ToList();

        Assert.NotEmpty(types);
        Assert.All(types, type => Assert.NotNull(WebhookEvent.ModelType(type)));
    }

    [Fact]
    public void A_signed_body_that_is_not_json_is_refused()
    {
        var signature = Webhook.Sign(Secret, Id, Timestamp, "not json");

        Assert.Throws<WebhookVerificationException>(() => VerifyAt(SentAt, payload: "not json", signature: signature));
    }
}
