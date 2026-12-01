namespace AgentFleet;

/// <summary>What the ruler is shown about one disputed test: the plan, the step, the test and output texts, and who wrote the test.</summary>
/// <param name="FrozenFiles">The frozen test files that hold the failing tests, as they are now.</param>
/// <param name="CheckOutput">The check's output, as the runner read it.</param>
/// <param name="DisputeReason">What the model said about the test, or what the step's model said at the end of its last round.</param>
/// <param name="ChangedFiles">The files the step changed.</param>
/// <param name="OwnTest">True when the step wrote the disputed tests itself rather than an earlier step.</param>
internal sealed record TestRulingParts(
    PlanRecord Plan,
    PlanStep Step,
    IReadOnlyList<TestFileText> FrozenFiles,
    string? CheckOutput,
    string DisputeReason,
    IReadOnlyList<TestFileText> ChangedFiles,
    bool OwnTest = false);
