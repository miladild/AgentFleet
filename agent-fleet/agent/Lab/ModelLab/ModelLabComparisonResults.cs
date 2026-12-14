using System.Globalization;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Reads a benchmark's results.jsonl for a comparison side. The fields are the ones bench/Invoke-Bench.ps1 writes per run.
/// Failure classes say what the line shows, in plain words; they never quote an error message, which can hold local paths.
/// </summary>
internal static class ModelLabComparisonResults
{
    private const int MaximumClassLength = 120;

    /// <summary>Reads each JSON line of a results file. A line that is not a JSON object with a task is skipped.</summary>
    public static IReadOnlyList<ModelLabRunRow> ParseRows(string text)
    {
        List<ModelLabRunRow> rows = [];
        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.TrimStart('\uFEFF').Trim();
            if (trimmed.Length == 0) continue;
            try
            {
                using JsonDocument document = JsonDocument.Parse(trimmed);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                string task = Text(root, "task");
                if (task.Length == 0) continue;
                rows.Add(new ModelLabRunRow(
                    task,
                    Text(root, "status") is { Length: > 0 } status ? status : "unknown",
                    Flag(root, "hiddenPass"),
                    Number(root, "minutes"),
                    (int)Number(root, "rounds"),
                    FailureClassOf(root)));
            }
            catch (JsonException)
            {
                // A line that is not JSON is not a run.
            }
        }

        return rows;
    }

    /// <summary>Totals the rows of one side over the tasks the comparison asked for, in the order it asked.</summary>
    public static ModelLabSide Summarize(string model, IReadOnlyList<string> tasks, IReadOnlyList<ModelLabRunRow> rows, BenchImportResult imported)
    {
        List<ModelLabTaskResult> perTask = [];
        foreach (string task in tasks)
        {
            ModelLabRunRow[] mine = [.. rows.Where(row => row.Task == task)];
            perTask.Add(new ModelLabTaskResult(
                task,
                mine.Length,
                mine.Count(row => row.HiddenPass),
                mine.Length == 0 ? "no runs" : string.Join(", ", mine.Select(row => row.Status).Distinct(StringComparer.Ordinal)),
                mine.Sum(row => row.Attempts),
                Math.Round(mine.Sum(row => row.Minutes), 1),
                string.Join(", ", mine.Select(row => row.FailureClass).Where(text => text.Length > 0).Distinct(StringComparer.Ordinal))));
        }

        ModelLabRunRow[] counted = [.. rows.Where(row => tasks.Contains(row.Task, StringComparer.Ordinal))];
        var totals = new ModelLabSideTotals(
            counted.Length, counted.Count(row => row.HiddenPass), Math.Round(counted.Sum(row => row.Minutes), 1), imported.Skipped);
        return new ModelLabSide(model, perTask, totals, imported.Imported, imported.Duplicates);
    }

    // Why a run did not pass, from the first thing the line records. A pass has no class.
    private static string FailureClassOf(JsonElement root)
    {
        string? failure = Text(root, "error") is { Length: > 0 } ? "error"
            : Flag(root, "timedOut") ? "timed out"
            : Flag(root, "stalled") ? "stalled"
            : Text(root, "blockedReason") is { Length: > 0 } blocked ? blocked
            : Text(root, "parkCauses") is { Length: > 0 } parked ? parked
            : Text(root, "status") is { Length: > 0 } status && status != "done" ? status
            : !Flag(root, "hiddenPass") ? "hidden tests failed"
            : null;
        if (failure is null) return string.Empty;
        return failure.Length <= MaximumClassLength ? failure : failure[..MaximumClassLength];
    }

    private static string Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? string.Empty : string.Empty;

    private static bool Flag(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static double Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) && double.IsFinite(number)
            ? number
            : 0;
}
