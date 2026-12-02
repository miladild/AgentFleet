namespace AgentFleet;

// Results of bench/Invoke-Bench.ps1 batches, imported by hand from results.jsonl and run.json. The counts say how
// many runs each machine and model did and how they ended. They never rank models and never measure speed.

/// <summary>One stored run. Stored as one JSON line; the import never changes a stored line.</summary>
internal sealed record BenchResultRow(
    string ImportId,
    DateTimeOffset ImportedAtUtc,
    string? Label,
    string PlanId,
    string Task,
    int? Run,
    string Status,
    bool HiddenPass,
    bool FalseAccept,
    bool Completed,
    bool TimedOut,
    int StepsDone,
    int StepsParked,
    string ParkCauses,
    IReadOnlyList<string> Nodes,
    string Model,
    DateTimeOffset? StartedAtUtc,
    bool Errored);

/// <summary>The counts for one machine and model. TooFew is set while the group has fewer runs than the judging minimum.</summary>
internal sealed record BenchModelGroup(
    string Node,
    string Model,
    int Runs,
    int DoneAndCorrect,
    int FalseAccepts,
    int Parked,
    int TimedOut,
    int Errors,
    IReadOnlyList<string> Tasks,
    bool TooFew,
    DateTimeOffset LastRunUtc);

/// <summary>One import as the models endpoint lists it: its id, label, when it was imported and how many runs it holds.</summary>
internal sealed record BenchImportSummary(string ImportId, string? Label, DateTimeOffset ImportedAtUtc, int Rows);

/// <summary>The models endpoint's answer: the window in days (null for all time), the groups and the imports.</summary>
internal sealed record BenchModelsResult(int? Days, IReadOnlyList<BenchModelGroup> Groups, IReadOnlyList<BenchImportSummary> Imports);

/// <summary>What one import did: runs added, runs already stored, lines skipped, and the models the import names.</summary>
internal sealed record BenchImportResult(int Imported, int Duplicates, int Skipped, IReadOnlyList<string> Models);

/// <summary>An import the endpoint answers with <see cref="StatusCode"/> and the reason, instead of a result.</summary>
internal sealed class BenchImportRefusedException(int statusCode, string message) : Exception(message)
{
    /// <summary>The HTTP status code the endpoint answers with.</summary>
    public int StatusCode { get; } = statusCode;
}
