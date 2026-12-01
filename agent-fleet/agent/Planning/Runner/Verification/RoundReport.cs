namespace AgentFleet;

// Where a round sits in the repair ladder and how long it ran, as its run-log event records them. Each field is null where the caller has none.
internal sealed record RoundPosition(int? Rung, int? Round, int? DurationSeconds);

// What a round reported for classification: the failure output, whether it passed, the files it changed, and its position.
internal sealed record RoundReport(string FailureOutput, bool Passed, IReadOnlyList<string> ChangedFiles, RoundPosition Position);
