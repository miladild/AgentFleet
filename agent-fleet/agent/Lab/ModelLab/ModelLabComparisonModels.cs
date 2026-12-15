namespace AgentFleet;

/// <summary>The body of a request to start a comparison: the machine, the two models, the tasks and the repeat count.</summary>
/// <param name="Node">The text machine to run on.</param>
/// <param name="Baseline">The installed model that is the baseline.</param>
/// <param name="Candidate">The installed model being compared.</param>
/// <param name="Tasks">The task ids to run.</param>
/// <param name="Repeat">How many times each task runs per side, 1 to 5.</param>
internal sealed record ModelLabComparisonRequest(string? Node, string? Baseline, string? Candidate, IReadOnlyList<string>? Tasks, int? Repeat);

/// <summary>The body of a request to save the source folder.</summary>
internal sealed record ModelLabSourceRequest(string? SourceDir);

/// <summary>The states a comparison can be in. Interrupted is a comparison a restart found still running.</summary>
internal static class ModelLabComparisonStatus
{
    /// <summary>The comparison is working.</summary>
    public const string Running = "running";

    /// <summary>Both sides finished and were imported.</summary>
    public const string Done = "done";

    /// <summary>A side could not run or import.</summary>
    public const string Failed = "failed";

    /// <summary>Stopped on request.</summary>
    public const string Cancelled = "cancelled";

    /// <summary>A restart found the comparison still running, so its process is gone.</summary>
    public const string Interrupted = "interrupted";
}

/// <summary>One line of a benchmark's results file, read for the comparison: what the run did and how it ended.</summary>
internal sealed record ModelLabRunRow(string Task, string Status, bool HiddenPass, double Minutes, int Attempts, string FailureClass);

/// <summary>One task's results on one side. Attempts are the plan rounds; the failure class says why a run did not pass.</summary>
internal sealed record ModelLabTaskResult(string Task, int Runs, int PassedHidden, string PlanStatus, int Attempts, double Minutes, string FailureClass);

/// <summary>
/// The totals of one side over every task. NotImported counts the lines of the side's results that the bench store refused,
/// such as a run without a plan id: they are shown here and are not in the bench results.
/// </summary>
internal sealed record ModelLabSideTotals(int Runs, int PassedHidden, double Minutes, int NotImported = 0);

/// <summary>One side of a comparison: its model, each task's results, the totals, and what the import stored.</summary>
/// WarmupSeconds is the time spent unloading the machine's models and loading the model under test. It is not in the task minutes.
internal sealed record ModelLabSide(
    string Model,
    IReadOnlyList<ModelLabTaskResult> Tasks,
    ModelLabSideTotals Totals,
    int Imported,
    int Duplicates,
    double WarmupSeconds = 0);

/// <summary>Whether the model lab is busy with a long job or a plan now, and the plain reason when it is.</summary>
internal sealed record ModelLabBusyStatus(bool Busy, string? Reason);

/// <summary>
/// A comparison: the baseline and the candidate run on the same tasks, one after the other. This record is what the lab keeps
/// and what the API answers. While a comparison runs, its side and progress are read from the live job.
/// </summary>
/// Each side does tasks times repeat runs; RunsPerSide holds that count.
internal sealed record ModelLabComparison(
    string Id,
    string Node,
    string Baseline,
    string Candidate,
    IReadOnlyList<string> Tasks,
    int Repeat,
    string Status,
    DateTimeOffset StartedUtc,
    DateTimeOffset? FinishedUtc,
    string? Error,
    string? Side,
    int CompletedRuns,
    int RunsPerSide,
    ModelLabSide? BaselineResult,
    ModelLabSide? CandidateResult,
    IReadOnlyList<string> OutputTail,
    int ElapsedSeconds = 0,
    string? CurrentTask = null);

/// <summary>A side that failed. Carries the script's last output lines for the page.</summary>
internal sealed class ModelLabJobException(string message, IReadOnlyList<string> output) : Exception(message)
{
    /// <summary>The last lines the script wrote.</summary>
    public IReadOnlyList<string> Output { get; } = output;
}
