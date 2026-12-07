namespace AgentFleet;

/// <summary>
/// One model attempt: the conversation, its edit check and the check that follows. The attempt's state and phases are in
/// ModelAttemptRunner.AttemptRun*.cs; this class holds the collaborators they use and runs one attempt.
/// </summary>
internal sealed partial class ModelAttemptRunner
{
    /// <summary>The run-log side of the attempt runner's collaborators: where contexts, hub mode and stuck steps are recorded.</summary>
    internal sealed record AttemptRunLog(PlanRunContexts Contexts, HubModeLog HubMode, StuckStepLog StuckLog);

    /// <summary>The work side of the attempt runner's collaborators: starting state, machines, frozen tests and the environment.</summary>
    internal sealed record AttemptWorkspace(StepStartingState StartingState, MachineAssignment Machines, FrozenTestKeeper FrozenTests,
        EnvironmentRepairer Environment);

    /// <summary>The check side of the attempt runner's collaborators: acceptance, the typecheck advisor and interrupted-step recovery.</summary>
    internal sealed record AttemptChecks(StepAcceptance Acceptance, TypecheckAdvisor Typecheck, InterruptedStepRecovery Recovery);

    /// <summary>What the attempts use beyond the plan runner's core. The attempt runner builds it once and hands it to every attempt.</summary>
    private sealed record AttemptCollaborators(
        PlanRunContexts Contexts,
        HubModeLog HubMode,
        StepStartingState StartingState,
        MachineAssignment Machines,
        FrozenTestKeeper FrozenTests,
        EnvironmentRepairer Environment,
        StuckStepLog StuckLog,
        StepAcceptance Acceptance,
        TypecheckAdvisor Typecheck,
        InterruptedStepRecovery Recovery);

    // The plan runner's shared core, and the collaborators the attempts use beyond it. Each member is held once, here.
    private readonly PlanRunnerCore _core;
    private readonly AttemptCollaborators _collaborators;

    /// <summary>
    /// The attempt runner. <paramref name="core"/> holds the store, tools, agent, logger, settings and optional services it
    /// shares with the plan runner; the other parameters are the collaborators the attempt uses, each one shared with the runner.
    /// </summary>
    public ModelAttemptRunner(PlanRunnerCore core, AttemptRunLog runLog, AttemptWorkspace workspace, AttemptChecks checks)
    {
        _core = core;
        _collaborators = new AttemptCollaborators(runLog.Contexts, runLog.HubMode, workspace.StartingState, workspace.Machines,
            workspace.FrozenTests, workspace.Environment, runLog.StuckLog, checks.Acceptance, checks.Typecheck, checks.Recovery);
    }

    /// <summary>Runs one model attempt at a step and returns its result. The attempt's state and phases are in AttemptRun.</summary>
    public async Task<ModelAttemptResult> RunAsync(AttemptRequest request, CancellationToken cancellationToken)
    {
        var run = new AttemptRun(_core, _collaborators, request, cancellationToken);
        return await run.RunAsync();
    }
}
