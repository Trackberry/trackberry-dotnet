using System.Text.Json;
using System.Text.Json.Serialization;

namespace ErpWorkerExample;

/// <summary>What the worker remembers between runs. Kept apart from the ERP's records: it is the worker's, not the ERP's.</summary>
public sealed class WorkerState
{
    /// <summary>When the last complete work poll started. Null before the first one: then everything waiting is imported.</summary>
    public DateTimeOffset? WorkCursor { get; set; }

    /// <summary>The same for the dates poll.</summary>
    public DateTimeOffset? DatesCursor { get; set; }

    /// <summary>Shipment id to the <c>updated_at</c> last processed. A shipment is skipped only when both match.</summary>
    [JsonRequired]
    public Dictionary<string, DateTimeOffset> Seen { get; set; } = new();

    /// <summary>Shipments started and not finished (see <c>ErpWorker</c>), in order: read by id on every pass, whatever the list says.</summary>
    [JsonRequired]
    public List<string> Waiting { get; set; } = new();
}

/// <summary>The state in a JSON file.</summary>
public sealed class StateStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, RespectNullableAnnotations = true };

    private readonly string _path;

    public StateStore(string path) => _path = path;

    public WorkerState Load()
    {
        if (!File.Exists(_path))
            return new WorkerState();
        try { return JsonSerializer.Deserialize<WorkerState>(File.ReadAllText(_path), Json) ?? throw new JsonException("it holds null"); }
        catch (JsonException e) { throw new InvalidDataException($"The state file {_path} is not readable: {e.Message}", e); }
    }

    public void Save(WorkerState state) => AtomicFile.Write(_path, JsonSerializer.Serialize(state, Json));
}

public static class AtomicFile
{
    /// <summary>
    /// Writes a temp file next to the target, flushes it to disk, then renames it over the target: a crash
    /// (of the process or the machine) leaves the old file or the new one, never half of one.
    /// </summary>
    public static void Write(string path, string contents)
    {
        var temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            file.Write(System.Text.Encoding.UTF8.GetBytes(contents));
            file.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}
