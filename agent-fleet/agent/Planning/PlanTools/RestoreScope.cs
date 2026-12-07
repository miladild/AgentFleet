namespace AgentFleet;

using WorkSnapshot = AgentFleet.PlanTools.WorkSnapshot;
using GitState = AgentFleet.PlanGitRepository.GitState;

/// <summary>Restoring the plan's project work to an earlier snapshot, and the state it is checked against.</summary>
internal sealed partial class PlanWorkSnapshots
{
    /// <summary>The git state of the project now, the snapshot being put back, and the project folder they describe.</summary>
    private sealed record RestoreScope(GitState State, WorkSnapshot Target, string WorkingDirectory);
}
