namespace AgentFleet;

/// <summary>
/// Where a round sits in the repair ladder and how long it ran, as its run-log event records them. Each field is
/// null where the caller has none.
/// </summary>
internal sealed record RoundPosition(int? Rung, int? Round, int? DurationSeconds);

/// <summary>
/// What a round reported for classification: the failure output, whether it passed, the files it changed, and its
/// position.
/// </summary>
internal sealed record RoundReport(string FailureOutput, bool Passed, IReadOnlyList<string> ChangedFiles, RoundPosition Position);
