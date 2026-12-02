namespace AgentFleet;

/// <summary>The steps a sandbox test has recorded so far, and the software it found missing on the machine.</summary>
internal sealed record SandboxTestProgress(List<SandboxTestStep> Steps, List<string> Missing);
