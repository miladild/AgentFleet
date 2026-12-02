namespace AgentFleet;

/// <summary>The notes a plan file carries besides its steps: the assumptions it states and the risks it names.</summary>
internal sealed record PlanFileNotes(IReadOnlyList<string> Assumptions, IReadOnlyList<string> Risks);
