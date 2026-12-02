namespace AgentFleet;

internal sealed partial class PlanTools
{
    /// <summary>The git state of the project now, the snapshot being put back, and the project folder they describe.</summary>
    private sealed record RestoreScope(GitState State, WorkSnapshot Target, string WorkingDirectory);
}
