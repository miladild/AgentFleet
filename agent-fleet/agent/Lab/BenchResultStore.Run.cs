using System.Globalization;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Bench result store, the run side: reads the run record of an import for its start time and the model each machine ran.
/// </summary>
internal sealed partial class BenchResultStore
{
    private static RunDetails ParseRun(JsonElement run)
    {
        if (run.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return NoRun;
        string text = run.ValueKind == JsonValueKind.String ? run.GetString() ?? string.Empty : run.GetRawText();
        if (string.IsNullOrWhiteSpace(text)) return NoRun;
        try
        {
            using JsonDocument document = JsonDocument.Parse(text.TrimStart((char)0xFEFF));
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Refused(StatusCodes.Status400BadRequest, RunMessage);
            DateTimeOffset? startedAtUtc = null;
            if (Text(root, "startedAtUtc") is { } started &&
                DateTimeOffset.TryParse(started, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed))
            {
                startedAtUtc = parsed;
            }

            var models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("nodes", out JsonElement nodes) && nodes.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement node in nodes.EnumerateArray())
                {
                    string? name = Text(node, "name");
                    string? model = Text(node, "model");
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(model)) models.TryAdd(name.Trim(), model.Trim());
                }
            }

            return new RunDetails(startedAtUtc, models);
        }
        catch (JsonException)
        {
            throw Refused(StatusCodes.Status400BadRequest, RunMessage);
        }
    }

    private const string RunMessage = "The run record is not a JSON object such as the run.json that a batch writes.";

    private sealed record RunDetails(DateTimeOffset? StartedAtUtc, IReadOnlyDictionary<string, string> ModelsByNode);
}
