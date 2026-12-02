namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    // The recovery of a worker with nothing to recover: no changed files, nothing to apply, no conflicts.
    private static readonly WorkerWorkspaceRecoveryAnalysis NothingToRecover = new([], [], []);

    private static FakeWorkerWorkspaceManager CleanWorkspaces() => new(NothingToRecover);
}
