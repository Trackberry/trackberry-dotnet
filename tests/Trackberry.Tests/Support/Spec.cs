using System.Text.Json;
using System.Text.Json.Nodes;

namespace Trackberry.Tests.Support;

/// <summary>Reads the examples of openapi/openapi.json, the snapshot the SDK was generated from.</summary>
public static class Spec
{
    private static readonly Lazy<JsonNode> Document = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "openapi.json")))!);

    public static JsonNode Root => Document.Value;

    /// <summary>The example of an operation's JSON answer, as a string.</summary>
    public static string Example(string path, string method, string status = "200") =>
        ExampleNode(path, method, status).ToJsonString();

    public static JsonNode ExampleNode(string path, string method, string status = "200")
    {
        var response = Root["paths"]![path]![method]!["responses"]![status]!;
        if (response["$ref"] is JsonNode reference)
            response = Resolve(reference.GetValue<string>());
        return response["content"]!["application/json"]!["example"]!.DeepClone();
    }

    /// <summary>A list example reshaped into one page: these items, this has_more.</summary>
    public static string Page(string path, IEnumerable<JsonNode> items, bool hasMore)
    {
        var page = ExampleNode(path, "get").AsObject();
        page["data"] = new JsonArray(items.Select(item => item.DeepClone()).ToArray());
        page["has_more"] = hasMore;
        return page.ToJsonString();
    }

    /// <summary>The first item of a list example with its id (or another cursor field) replaced.</summary>
    public static JsonNode Item(string path, string cursorField, string cursor)
    {
        var item = ExampleNode(path, "get")["data"]![0]!.DeepClone();
        item[cursorField] = cursor;
        return item;
    }

    public static IEnumerable<string> WebhookTypes => Root["webhooks"]!.AsObject().Select(entry => entry.Key);

    private static JsonNode Resolve(string reference)
    {
        JsonNode node = Root;
        foreach (var part in reference.TrimStart('#', '/').Split('/'))
            node = node[part]!;
        return node;
    }

    public static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
