using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Bench result store, the row side: turns one JSON line of an import into a row and resolves the model each run used
/// from the machines it ran on.
/// </summary>
internal sealed partial class BenchResultStore
{
    private static BenchResultRow? ParseRow(string line, DateTimeOffset importedAtUtc, string? label, DateTimeOffset? startedAtUtc,
        IReadOnlyDictionary<string, string> models)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (RequiredFields(root) is not { } fields) return null;

            bool hiddenPass = Flag(root, "hiddenPass");
            IReadOnlyList<string> nodes = SplitNodes(Text(root, "models"));
            return new BenchResultRow(
                ImportId: string.Empty,
                ImportedAtUtc: importedAtUtc,
                Label: label,
                PlanId: fields.PlanId,
                Task: fields.Task,
                Run: Integer(root, "run"),
                Status: fields.Status,
                HiddenPass: hiddenPass,
                // Derived, never copied: a done plan whose hidden tests failed is a false accept whatever the line says.
                FalseAccept: fields.Status == Done && !hiddenPass,
                Completed: Flag(root, "completed"),
                TimedOut: Flag(root, "timedOut"),
                StepsDone: Integer(root, "stepsDone") ?? 0,
                StepsParked: Integer(root, "stepsParked") ?? 0,
                ParkCauses: Text(root, "parkCauses") ?? string.Empty,
                Nodes: nodes,
                Model: ResolveModel(nodes, models),
                StartedAtUtc: startedAtUtc,
                Errored: !string.IsNullOrWhiteSpace(Text(root, "error")));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The three text fields every row needs, trimmed; null when one of them is missing or empty.
    private static (string PlanId, string Task, string Status)? RequiredFields(JsonElement root)
    {
        string? planId = Text(root, "planId")?.Trim();
        string? task = Text(root, "task")?.Trim();
        string? status = Text(root, "status")?.Trim();
        return string.IsNullOrEmpty(planId) || string.IsNullOrEmpty(task) || string.IsNullOrEmpty(status)
            ? null
            : (planId, task, status);
    }

    private static IReadOnlyDictionary<string, string> ModelMap(Dictionary<string, string?>? models)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (models is null) return map;
        foreach ((string node, string? model) in models)
        {
            if (!string.IsNullOrWhiteSpace(node) && !string.IsNullOrWhiteSpace(model)) map.TryAdd(node.Trim(), model.Trim());
        }

        return map;
    }

    // One machine is the model it ran. Several machines with the same model are that model. Several machines with
    // different models are "mixed". A machine without a known model makes the row "not recorded", never a guess.
    private static string ResolveModel(IReadOnlyList<string> nodes, IReadOnlyDictionary<string, string> models)
    {
        if (nodes.Count == 0) return NotRecorded;
        string[] known = nodes.Where(models.ContainsKey).Select(node => models[node]).ToArray();
        string[] distinct = known.Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length > 1) return Mixed;
        return distinct.Length == 1 && known.Length == nodes.Count ? distinct[0] : NotRecorded;
    }

    private static IReadOnlyList<string> SplitNodes(string? models) =>
        (models ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static IReadOnlyList<string> ModelNames(IEnumerable<BenchResultRow> rows) =>
        rows.Select(row => row.Model)
            .Where(model => model is not (NotRecorded or Mixed))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool Flag(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static int? Integer(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int number)
            ? number
            : null;
}
