namespace AgentFleet;

/// <summary>The files a step may write as they are now, and the diff of what changed in them since the step began.</summary>
/// <param name="Files">The files as they are now; empty when none is readable.</param>
/// <param name="Diff">What changed since the step began; empty when nothing did.</param>
internal sealed record PacketChanges(IReadOnlyList<PacketFile> Files, string Diff);
