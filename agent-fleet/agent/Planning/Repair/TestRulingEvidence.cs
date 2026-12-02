namespace AgentFleet;

/// <summary>What the ruler is told went wrong: the check's output as the runner read it, and the reason the test is disputed.</summary>
/// <param name="CheckOutput">The check's output, as the runner read it.</param>
/// <param name="DisputeReason">What the model said about the test, or what the step's model said at the end of its last round.</param>
internal sealed record TestRulingEvidence(string? CheckOutput, string DisputeReason);
