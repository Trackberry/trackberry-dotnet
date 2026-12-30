using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trackberry.Client;
using Trackberry.Model;
using Trackberry.Tests.Support;
using Xunit;

namespace Trackberry.Tests;

public class ErpSetupsAndFormsTests
{
    [Fact]
    public async Task A_setup_is_sent_and_read_back_with_its_content_whole()
    {
        const string content = """{"steps":[{"field":"shipment.vessel","point":null,"ratio":1.5}],"handle":9007199254740993,"camelCase":true}""";
        var setup = Spec.ExampleNode("/erp_setups", "post", "201");
        setup["content"] = JsonNode.Parse(content);
        var fake = new FakeHandler().Json(HttpStatusCode.Created, setup.ToJsonString());
        using var client = Clients.Make(fake);

        var saved = (await client.ErpSetups.CreateErpSetupAsync(new CreateErpSetupRequest("Orders", "erp", JsonSerializer.Deserialize<Dictionary<string, object>>(content)!))).Created()!;

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(content), JsonNode.Parse(fake.Requests.Single().Body!)!["content"]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(content), JsonSerializer.SerializeToNode(saved.Content)));
        Assert.False(string.IsNullOrEmpty(fake.Requests[0].Header("Idempotency-Key")));
    }

    [Fact]
    public async Task Setups_are_listed_updated_and_read_at_a_version()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, Spec.Example("/erp_setups", "get"))
            .Json(HttpStatusCode.OK, Spec.Example("/erp_setups/{id}", "patch"))
            .Json(HttpStatusCode.OK, Spec.Example("/erp_setups/{id}", "get"));
        using var client = Clients.Make(fake);

        var listed = (await client.ErpSetups.ListErpSetupsAsync()).Ok()!.Data[0];
        await client.ErpSetups.UpdateErpSetupAsync(listed.Id, new UpdateErpSetupRequest(new Dictionary<string, object> { ["steps"] = Array.Empty<object>() }, listed.VarVersion));
        await client.ErpSetups.GetErpSetupAsync(listed.Id, version: 1);

        Assert.Equal(HttpMethod.Patch, fake.Requests[1].Method);
        // Without it, a colleague's newer version would be overwritten.
        Assert.Equal(listed.VarVersion, (int)JsonNode.Parse(fake.Requests[1].Body!)!["base_version"]!);
        Assert.EndsWith($"/erp_setups/{listed.Id}?version=1", fake.Requests[2].Uri.ToString());
    }

    [Fact]
    public async Task Every_setup_is_listed_page_after_page()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.OK, Spec.Page("/erp_setups", new[] { Spec.Item("/erp_setups", "id", "ers_9") }, hasMore: true))
            .Json(HttpStatusCode.OK, Spec.Page("/erp_setups", new[] { Spec.Item("/erp_setups", "id", "ers_8") }, hasMore: false));
        using var client = Clients.Make(fake);

        var ids = new List<string>();
        await foreach (var setup in client.ListAllAsync((after, ct) => client.ErpSetups.ListErpSetupsAsync(startingAfter: after, cancellationToken: ct))) ids.Add(setup.Id);

        Assert.Equal(new[] { "ers_9", "ers_8" }, ids);
        Assert.EndsWith("starting_after=ers_9", fake.Requests[1].Uri.ToString());
    }

    // Each reading costs, so a retry has to carry the same key, and the whole picture again.
    [Fact]
    public async Task A_form_reading_is_retried_with_one_key_and_all_its_parts()
    {
        var fake = new FakeHandler()
            .Json(HttpStatusCode.ServiceUnavailable, "{}")
            .Json(HttpStatusCode.Created, Spec.Example("/erp_form_readings", "post", "201"))
            .Json(HttpStatusCode.OK, Spec.Example("/erp_form_readings/{id}", "get"));
        using var client = Clients.Make(fake);
        using var picture = new MemoryStream(Encoding.UTF8.GetBytes("the picture's bytes"));

        var sent = (await client.ErpForms.CreateErpFormReadingAsync(new FileParameter(picture, "form.png", "image/png"), """[{"id":"vessel"}]""", """[{"id":7}]""", erpNotes: "Schiff is the vessel")).Created()!;
        var read = (await client.ErpForms.GetErpFormReadingAsync(sent.Id)).Ok()!;

        Assert.Equal(ErpFormReading.StatusEnum.Pending, sent.Status);
        Assert.Equal(ErpFormReading.StatusEnum.Ready, read.Status);
        Assert.NotEmpty(read.Matches);
        Assert.False(string.IsNullOrEmpty(fake.Requests[0].Header("Idempotency-Key")));
        Assert.Equal(fake.Requests[0].Header("Idempotency-Key"), fake.Requests[1].Header("Idempotency-Key"));
        Assert.All(fake.Requests.Take(2), request =>
        {
            foreach (var part in new[] { "the picture's bytes", "image/png", """[{"id":"vessel"}]""", """[{"id":7}]""", "Schiff is the vessel", "erp_notes" })
                Assert.Contains(part, request.Body);
        });
    }

    // Windows names a control by a handle, and the API takes ids of up to 64 bits.
    [Fact]
    public async Task A_match_keeps_a_control_id_beyond_32_bits()
    {
        var reading = Spec.ExampleNode("/erp_form_readings/{id}", "get");
        reading["matches"]![0]!["control"] = 5_000_000_000;
        using var client = Clients.Make(new FakeHandler().Json(HttpStatusCode.OK, reading.ToJsonString()));

        var read = (await client.ErpForms.GetErpFormReadingAsync("efr_12")).Ok()!;

        Assert.Equal(5_000_000_000, read.Matches[0].Control);
    }
}
