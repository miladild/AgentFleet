namespace AgentFleet;

/// <summary>
/// The test files one accepted tests step left behind. They are fixed for the rest of the plan: the worker refuses to change
/// them, a restore puts back one that a command changed, and the step that implements them must make them pass.
/// </summary>
internal sealed record PlanFrozenTestSet(int StepId, string Command, IReadOnlyList<PlanFrozenTestFile> Files);

/// <summary>A frozen test file: its project-relative path and the SHA-256 of the content that was accepted.</summary>
internal sealed record PlanFrozenTestFile(string Path, string Sha256);
