namespace AgentFleet;

/// <summary>The test files the ruler is shown: the frozen files that hold the failing tests, as they are now, and the files the step changed.</summary>
internal sealed record TestRulingFiles(IReadOnlyList<TestFileText> Frozen, IReadOnlyList<TestFileText> Changed);
