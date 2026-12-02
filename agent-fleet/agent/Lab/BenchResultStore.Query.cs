namespace AgentFleet;

/// <summary>
/// Bench result store, the query side: counts of stored runs by machine and model, with the imports they came from.
/// </summary>
internal sealed partial class BenchResultStore
{
    /// <summary>Counts by machine and model. A window keeps runs that started within the last <paramref name="days"/> days.</summary>
    public BenchModelsResult Models(int? days, DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            IReadOnlyList<BenchResultRow> rows = ReadRows();
            DateTimeOffset? since = days is null ? null : nowUtc.AddDays(-days.Value);
            BenchModelGroup[] groups = rows
                .Where(row => since is null || AsOf(row) >= since.Value)
                .GroupBy(row => (Node: NodeKey(row.Nodes), row.Model))
                .Select(grouped => Summarize(grouped.Key.Node, grouped.Key.Model, grouped.ToArray()))
                .OrderBy(group => group.Node, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Model, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            BenchImportSummary[] imports = rows
                .GroupBy(row => row.ImportId, StringComparer.Ordinal)
                .Select(grouped => new BenchImportSummary(grouped.Key, grouped.First().Label, grouped.First().ImportedAtUtc, grouped.Count()))
                .OrderByDescending(summary => summary.ImportedAtUtc)
                .ToArray();
            return new BenchModelsResult(days, groups, imports);
        }
    }

    private static BenchModelGroup Summarize(string node, string model, IReadOnlyList<BenchResultRow> rows) => new(
        node,
        model,
        rows.Count,
        rows.Count(row => row.Status == Done && row.HiddenPass && !row.FalseAccept),
        rows.Count(row => row.FalseAccept),
        rows.Count(row => row.StepsParked > 0),
        rows.Count(row => row.TimedOut),
        rows.Count(row => row.Errored),
        rows.Select(row => row.Task).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
        rows.Count < MinimumRunsToJudge,
        rows.Max(row => AsOf(row)));

    private static DateTimeOffset AsOf(BenchResultRow row) => row.StartedAtUtc ?? row.ImportedAtUtc;

    private static string NodeKey(IReadOnlyList<string> nodes) => nodes.Count == 0 ? NotRecorded : string.Join(',', nodes);
}
